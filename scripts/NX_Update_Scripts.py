# -*- coding: utf-8 -*-
# NX_Update_Scripts.py
# SCRIPT_VERSION: V1.27
"""
Апдейтер NX / Designcenter для Windows: GitHub manifest или папка обновлений.

После подтверждения общей настройки WebView2 может оставаться в памяти до выхода из NX.
Проверка каталога и запуск WebView2 идут параллельно; Применить выбранное — только
выбранные исходники. Каталог ограничивает список и для режима folder. SHA-256, внутренняя версия и постоянное имя проверяются
до записи. Новые скрипты не отмечены автоматически. Местные правки и файлы
без подтверждённого происхождения требуют ручного выбора.

Папка скриптов выбирается в настройках. Путь хранится в NX_Update_Scripts.ini
рядом с запускаемым журналом. Уже установленные файлы не переносятся. Старые [Paths] и
[Options] читаются; новый [Source] задаёт github/folder и постоянный Raw URL.
Рабочие пути, кнопки NX и пользовательские INI сохраняются. Новые INI создаются
из примеров только при первоначальной установке; существующие не заменяются.
INI и Excel нумератора находятся рядом с установленным скриптом. При переходе
с прежней папки переносятся существующие настройки и история после обновления
кода. Отсутствие INI/Excel не блокирует обновление. Подключение реестра или новая
нумерация выбираются отдельно; пустой реестр — только по явному выбору.
Новые кнопки не создаются.

Запись использует проверенный промежуточный файл рядом с назначением и замену
целого файла. При обычной ошибке выполняется откат из памяти. При аварийном
завершении промежуточные .pending не исполняются; остатки завершённых процессов
удаляются при следующем запуске. Постоянных копий, отчётов и логов нет.
Сам апдейтер заменяется последним, после закрытия окна и завершения потоков.
Новая редакция работает при следующем запуске. Python/NXOpen из скачанных
исходников во время проверки и установки не запускаются.

Версии: V1, V1.01, ..., V1.10, V1.25.01. Читаются также старые VERSION/__version__.
Служебная SHA-256 отметка в конце установленного файла сохраняет контроль
местных изменений; в исходники GitHub эта отметка не включается.
"""

import ast
import configparser
import ctypes
import fnmatch
import hashlib
import io
import json
import ntpath
import os
import posixpath
import queue
import re
import threading
import tokenize
import ssl
import stat
import struct
import uuid
import urllib.parse
import urllib.request
import sys
import traceback
import time
import zipfile
import xml.etree.ElementTree as ET
from collections import defaultdict
from contextlib import ExitStack, contextmanager

SCRIPT_VERSION = "V1.27"
SCRIPT_NAME = "Обновление скриптов NX"
SCRIPT_AUTHOR = bytes(value ^ ((0x5D + index * 11) & 0xFF)
                      for index, value in enumerate((63, 17, 83, 62, 221, 251, 241, 211, 234, 134, 164, 174, 153, 148, 215, 42, 89, 95, 10))).decode('utf-8')
DEFAULT_WORKING_FOLDER = r"C:\ProgramData\NX_SCRIPTS"
DEFAULT_UPDATE_FOLDER = ''
RAW_ROOT = 'https://raw.githubusercontent.com/TonyFoxxxx/NXOpen-SCRIPTS/main/'
DEFAULT_MANIFEST_URL = RAW_ROOT + 'manifest.json'
NUMBERING_DATA_FOLDER = r'C:\ProgramData\3_NX_DATA'  # Legacy source, never a new installation target.
MAX_MANIFEST_SIZE = 1024 * 1024
HTTP_TIMEOUT = 20
UPDATER_ID = 'nx_update_scripts'
CONFIG_FILENAME = 'NX_Update_Scripts.ini'
LEGACY_UPDATER_ID = 'nx_update_script_buttons'
LEGACY_CONFIG_FILENAME = 'NX_Update_Script_Buttons.ini'
MAX_CONFIG_SIZE = 256 * 1024
SCRIPT_EXTENSIONS = {".py", ".cs", ".vb"}
MAX_SCRIPT_SIZE = 16 * 1024 * 1024
MAX_BATCH_SIZE = 128 * 1024 * 1024
VERSION_RE = re.compile(r"^(.*?)[ _.-]v(\d+(?:\.\d+)*)(?:\s*\(\d+\))?$", re.I)
COPY_RE = re.compile(r"\s*\(\d+\)$")
SKIP_FOLDERS = {".git", "__pycache__", "архив", "история", "archive", "history", "backup", "backups"}
MARKER = "NX_UPDATER_INSTALLED_V1 "
SCRIPT_LABELS = {
    'nx_rename_operations_in_selected_folder.cs': '<RENAME>',
    'planarchik.cs': '<Tool_ON>',
    'nx_setup_prototype.py': '<SETUP>',
    'nx_number_program_folders.cs': '<Folder_Numbering>',
    'nx_export_drawing_to_pdf.cs': 'EXPORT .PDF',
    'nx_open_project_folder.cs': '<PROJECT_FOLDER>',
    'nx_open_setup_cards_folder.py': '<SETUP_FOLDER>',
    'nx_open_frez_tsekh_folder.cs': '<FREZ_FOLDER>',
    'nx_eskd_format_gost_a.cs': 'ESKD',
    'nx_export_current_view_to_dxf.cs': 'EXPORT_TO_DXF',
    'nx_tool_d_to_description.cs': '<TOOL_D>',
    'nx_postprocess_to_machine.cs': '<POST>',
    'nx_cam_setup_tools.cs': '<NEW_PROJECT>',
}


def window_title(purpose=''):
    title = SCRIPT_NAME + ' — ' + SCRIPT_VERSION + ' — ' + SCRIPT_AUTHOR
    return title + ' — ' + purpose if purpose else title



def version_key(parts):
    parts = tuple(parts)
    while len(parts) > 1 and parts[-1] == 0:
        parts = parts[:-1]
    return parts


def has_newer_version(row):
    """Only a known newer release of an installed script gets a green cell."""
    installed = row.get('identity', (None, None, None))[1]
    available = row.get('available_version')
    return (row.get('operation') == 'update' and installed is not None
            and available is not None and version_key(available) > version_key(installed))


def script_identity(path):
    stem, ext = ntpath.splitext(ntpath.basename(path))
    if ext.lower() not in SCRIPT_EXTENSIONS:
        return None
    match = VERSION_RE.fullmatch(stem)
    if match:
        family, number = match.group(1), match.group(2)
        return (family.casefold(), ext.lower()), version_key(int(x) for x in number.split(".")), number
    return (COPY_RE.sub("", stem).casefold(), ext.lower()), None, "без версии"


def stable_script_name(path):
    """Normalize a release name, without changing the case of the base name."""
    stem, ext = ntpath.splitext(ntpath.basename(path))
    match = VERSION_RE.fullmatch(stem)
    stem = match.group(1) if match else COPY_RE.sub('', stem)
    reserved = stem.split('.')[0].rstrip(' ').upper()
    if (ext.lower() not in SCRIPT_EXTENSIONS or not stem or stem != stem.strip()
            or stem.endswith('.') or any(ord(c) < 32 or c in '<>:"/\\|?*' for c in stem)
            or reserved in {'CON', 'PRN', 'AUX', 'NUL', 'CONIN$', 'CONOUT$'}
            or re.fullmatch(r'(?:COM|LPT)[1-9¹²³]', reserved)):
        raise ValueError('Недопустимое имя рабочего файла Windows: ' + ntpath.basename(path))
    name = stem + ext.lower()
    if script_identity(name)[0] != script_identity(path)[0]:
        raise ValueError('Неоднозначное имя: повторный суффикс версии или копии. Переименуйте источник: ' + ntpath.basename(path))
    return name


def path_key(path):
    return ntpath.normcase(ntpath.normpath(path))

def iter_scripts(folder, recursive, cancelled, include_empty=False):
    pending = [(folder, 0)]
    while pending:
        if cancelled.is_set():
            return
        current, depth = pending.pop()
        try:
            with os.scandir(current) as iterator:
                entries = list(iterator)
        except OSError as exc:
            # Partial searches could silently select an older release.
            raise OSError("Не удалось прочитать папку:\n{}\n{}".format(current, exc))
        for item in sorted(entries, key=lambda x: x.name.casefold()):
            if cancelled.is_set():
                return
            if item.is_symlink():
                continue
            if item.is_dir(follow_symlinks=False):
                if recursive and item.name.casefold() not in SKIP_FOLDERS:
                    attrs = getattr(item.stat(follow_symlinks=False), "st_file_attributes", 0)
                    if attrs & 0x400:  # Do not traverse Windows junctions/reparse points.
                        continue
                    if depth >= 20:
                        raise ValueError("Слишком большая вложенность папок: " + item.path)
                    pending.append((item.path, depth + 1))
            elif item.is_file(follow_symlinks=False) and script_identity(item.name):
                if include_empty or item.stat(follow_symlinks=False).st_size > 0:
                    yield os.path.abspath(item.path)

def choose_candidate(group, candidates, cancelled=None, cache=None):
    family, current_version, _ = group["identity"]
    items = []
    seen = set()
    issues = []
    cache = {} if cache is None else cache
    for path in candidates:
        if cancelled is not None and cancelled.is_set():
            return dict(group, new_path='', status='Отменено', eligible=False, checked=False)
        identity = script_identity(path)
        if not identity or identity[0] != family or path_key(path) in seen:
            continue
        seen.add(path_key(path))
        key = path_key(path)
        if key not in cache:
            try:
                raw = read_script(path)
                info = internal_info(path, raw)
                if info['version'] is None:
                    raise ValueError('Внутри файла нет версии SCRIPT_VERSION / VERSION')
                if info['dirty']:
                    raise ValueError('Код изменён после служебной отметки; подготовьте исходник без устаревшей отметки')
                cache[key] = {'path': path, 'version': info['version'],
                              'label': info['label'], 'source_hash': digest(raw)}
            except Exception as exc:
                cache[key] = {'error': str(exc)}
        record = cache[key]
        if 'error' in record:
            issues.append(path + ': ' + record['error'])
        else:
            items.append(record)
    row = dict(group, new_path="", status="Не найдена", eligible=False, checked=False,
               available_label='—', source_issues=issues)
    if not items:
        if issues:
            row.update(status='Нет источника с читаемой версией; см. подробности', available_label='нет версии')
        return row
    highest = max(item['version'] for item in items)
    best = [item for item in items if item['version'] == highest]
    row['available_label'] = best[0]['label']
    if len(best) != 1:
        row["status"] = "Неоднозначно: {} файла(-ов) одной версии".format(len(best))
        row["alternatives"] = [item['path'] for item in best]
        return row
    candidate = best[0]
    path, new_version = candidate['path'], candidate['version']
    row["new_path"] = path
    row.update(source_hash=candidate['source_hash'], available_version=new_version)
    if current_version is not None and new_version < current_version:
        row["status"] = "В папке более старая версия"
    elif path_key(path) == path_key(group["path"]):
        row["status"] = "Это сам рабочий файл"
    elif current_version is None:
        row.update(status='Нет версии на ПК — можно обновить', eligible=True)
    elif new_version > current_version:
        row.update(status="Новая версия", eligible=True, checked=True)
    else:
        row.update(status="Проверка содержимого той же версии", eligible=True)
    if issues and row['eligible']:
        row.update(checked=False, status='Есть источники без версии / с ошибкой — вручную')
    return row

def resolve_setting_path(value, base_folder):
    value = value.strip()
    if len(value) >= 2 and value[0] == value[-1] == '"':
        value = value[1:-1]
    value = ntpath.expandvars(os.path.expandvars(value))
    if not value or '\x00' in value or '\n' in value or '\r' in value:
        raise ValueError('В INI указан пустой или недопустимый путь')
    if re.search(r'%[A-Za-z_][A-Za-z0-9_]*%', value):
        raise ValueError('Не найдена переменная окружения в пути: ' + value)
    drive, _ = ntpath.splitdrive(value)
    if drive:
        if not ntpath.isabs(value):
            raise ValueError('Укажите полный путь вместо ' + value)
        return ntpath.normpath(value)
    if os.path.isabs(value):
        return os.path.normpath(value)
    return os.path.abspath(os.path.join(base_folder, value.replace('\\', os.sep)))


def excluded_script(path, patterns):
    identity = script_identity(path)
    if not identity or identity[0] in {(UPDATER_ID, '.py'), (LEGACY_UPDATER_ID, '.py')}:
        return True
    name = ntpath.basename(path).casefold()
    return any(fnmatch.fnmatchcase(name, pattern.casefold()) for pattern in patterns)


def _ini_text(raw):
    """Return text and a reversible codec, retaining any encoding marker."""
    for marker, codec in ((b'\xff\xfe', 'utf-16-le'), (b'\xfe\xff', 'utf-16-be'),
                          (b'\xef\xbb\xbf', 'utf-8')):
        if raw.startswith(marker):
            return raw[len(marker):].decode(codec), marker, codec
    try:
        return raw.decode('utf-8'), b'', 'utf-8'
    except UnicodeDecodeError:
        return raw.decode('cp1251'), b'', 'cp1251'


def config_parser(raw=None):
    parser = configparser.ConfigParser(interpolation=None, delimiters=('=',),
                                       inline_comment_prefixes=None, strict=True)
    parser.optionxform = str
    if raw is not None:
        if len(raw) > MAX_CONFIG_SIZE:
            raise ValueError('INI превышает 256 КБ')
        text, _, _ = _ini_text(raw)
        parser.read_string(text)
    return parser


def config_section(parser, name):
    matches = [s for s in parser.sections() if s.casefold() == name.casefold()]
    if len(matches) > 1:
        raise ValueError('Раздел [' + name + '] повторяется')
    result = {}
    for key, value in parser.items(matches[0]) if matches else []:
        folded = key.casefold()
        if folded in result:
            raise ValueError('Параметр ' + key + ' повторяется в [' + name + ']')
        result[folded] = value
    return result


def load_settings(script_path, allow_unset_folder=False):
    folder = os.path.dirname(os.path.abspath(script_path))
    stable_path = os.path.join(folder, CONFIG_FILENAME)
    matching_path = os.path.splitext(os.path.abspath(script_path))[0] + '.ini'
    legacy_path = os.path.join(folder, LEGACY_CONFIG_FILENAME)
    config_path = stable_path
    for candidate in (stable_path, matching_path, legacy_path):
        if os.path.isfile(candidate):
            config_path = candidate
            break
    settings = {'config_path': config_path, 'working_folder': DEFAULT_WORKING_FOLDER,
                'update_folder': DEFAULT_UPDATE_FOLDER, 'update_recursive': True,
                'source_type': 'github', 'manifest_url': DEFAULT_MANIFEST_URL,
                'working_recursive': False, 'exclude_files': ('NX_Update_Scripts*.py',),
                '_config_bytes': None}
    try:
        with open(config_path, 'rb') as stream:
            raw = stream.read(MAX_CONFIG_SIZE + 1)
    except FileNotFoundError:
        return settings
    try:
        parser = config_parser(raw)
        paths, options = config_section(parser, 'Paths'), config_section(parser, 'Options')
        source = config_section(parser, 'Source')
        try:
            working = resolve_setting_path(paths.get('working_folder', ''), folder)
        except ValueError:
            if not allow_unset_folder:
                raise
            working = ''  # The picker can repair a missing path. Never scan the current directory.

        def boolean(key, default):
            value = options.get(key, default).strip().casefold()
            if value in ('yes', 'true', '1', 'on', 'да'):
                return True
            if value in ('no', 'false', '0', 'off', 'нет'):
                return False
            raise ValueError('Для ' + key + ' укажите yes или no')

        source_type = source.get('type', 'github').strip().lower()
        if source_type not in ('github', 'folder'):
            raise ValueError('В [Source] type должен быть github или folder')
        manifest_url = source.get('manifest_url', DEFAULT_MANIFEST_URL).strip()
        validate_raw_url(manifest_url, manifest=True)
        update_folder = paths.get('update_folder', '').strip()
        if source_type == 'folder' and not update_folder:
            raise ValueError('Для источника folder укажите update_folder')
        settings.update(working_folder=working,
                        update_folder=resolve_setting_path(update_folder, folder) if update_folder else '',
                        source_type=source_type, manifest_url=manifest_url,
                        update_recursive=boolean('search_update_subfolders', 'yes'),
                        working_recursive=boolean('search_working_subfolders', 'no'),
                        exclude_files=tuple(p.strip() for p in options.get(
                            'exclude_files', 'NX_Update_Scripts*.py').split(';') if p.strip()),
                        _config_bytes=raw)
        # V1.03 [Scripts] is intentionally ignored: every check discovers the folder afresh.
        return settings
    except (configparser.Error, ValueError) as exc:
        raise ValueError('Ошибка в INI ' + config_path + '\n' + str(exc))


def settings_payload(settings):
    parser = config_parser(settings['_config_bytes'])
    for section in list(parser.sections()):
        if section.casefold() == 'scripts':
            parser.remove_section(section)

    def update_section(name, values):
        existing = next((s for s in parser.sections() if s.casefold() == name.casefold()), None)
        if existing is None:
            parser.add_section(name)
            existing = name
        # Preserve unrelated options and sections, including user-specific settings.
        for key in list(parser[existing]):
            if key.casefold() in values:
                parser.remove_option(existing, key)
        for key, value in values.items():
            parser.set(existing, key, value)

    folder = os.path.dirname(settings['config_path'])
    update_section('Paths', {
        'working_folder': resolve_setting_path(settings['working_folder'], folder),
        'update_folder': resolve_setting_path(settings['update_folder'], folder) if settings['update_folder'] else '',
    })
    update_section('Source', {'type': settings['source_type'], 'manifest_url': settings['manifest_url']})
    update_section('Options', {
        'search_update_subfolders': 'yes' if settings['update_recursive'] else 'no',
        'search_working_subfolders': 'yes' if settings['working_recursive'] else 'no',
        'exclude_files': '; '.join(settings['exclude_files']),
    })
    output = io.StringIO()
    output.write('; ' + os.path.basename(settings['config_path']) + ' — ' + SCRIPT_VERSION + '\n')
    output.write('; Параметры читаются при запуске.\n')
    output.write('; Список скриптов определяется автоматически при каждой проверке.\n\n')
    parser.write(output)
    payload = output.getvalue().replace('\n', '\r\n').encode('utf-8-sig')
    if len(payload) > MAX_CONFIG_SIZE:
        raise ValueError('INI превышает 256 КБ')
    return payload


def working_folder_payload(settings):
    """Change only [Paths] working_folder; retain comments, other keys and legacy INIs."""
    raw, folder = settings['_config_bytes'], settings['working_folder']
    if raw is None:
        return settings_payload(settings)
    text, marker, codec = _ini_text(raw)
    lines = text.splitlines(keepends=True)
    newline = '\r\n' if '\r\n' in text else '\n'
    section, insert = '', None
    for i, line in enumerate(lines):
        m = re.match(r'^\s*\[([^\]]+)\]', line)
        if m:
            section = m.group(1).casefold()
            if section == 'paths':
                insert = i + 1
        elif section == 'paths':
            key = re.match(r'^([ \t]*working_folder[ \t]*=[ \t]*)', line, re.I)
            if key:
                lines[i] = key.group(1) + folder + line[len(line.rstrip('\r\n')):]
                break
    else:
        entry = 'working_folder=' + folder + newline
        if insert is None:
            lines.append((newline if text and not text.endswith(('\r','\n')) else '') +
                         '[Paths]' + newline + entry)
        else:
            lines.insert(insert, ('' if lines[insert-1].endswith(('\r','\n')) else newline) + entry)
    updated = ''.join(lines)
    try:
        payload = marker + updated.encode(codec)
    except UnicodeEncodeError:
        payload = updated.encode('utf-8-sig')
    # Reject ambiguous INI constructs (e.g. a continued setting) before any write.
    parsed = config_parser(payload)
    if config_section(parsed, 'Paths').get('working_folder') != folder:
        raise ValueError('Не удалось однозначно записать working_folder в INI.')
    return payload


def save_settings(settings, folder_only=False):
    payload = working_folder_payload(settings) if folder_only else settings_payload(settings)
    before = settings['_config_bytes']
    if payload != before:
        commit_jobs([dict(path=os.path.abspath(settings['config_path']), data=payload,
                          expected=digest(before) if before is not None else None,
                          create=before is None, is_self=False)])
    return dict(settings, _config_bytes=payload)


def configured_buttons(settings, cancelled):
    buttons = []
    for path in iter_scripts(settings['working_folder'], settings['working_recursive'], cancelled, include_empty=True):
        if excluded_script(path, settings['exclude_files']):
            continue
        name = ntpath.basename(path)
        buttons.append({'path': path, 'identity': script_identity(path),
                        'titles': [SCRIPT_LABELS.get(name.casefold(), name)]})
    return sorted(buttons, key=lambda b: path_key(b['path']))


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read_script(path):
    with open(path, 'rb') as stream:
        data = stream.read(MAX_SCRIPT_SIZE + 1)
    if not data:
        raise ValueError('Пустой файл: ' + path)
    if len(data) > MAX_SCRIPT_SIZE:
        raise ValueError('Скрипт превышает 16 МБ: ' + path)
    return data


def marker_codec(data):
    for bom, encoding in ((b'\xff\xfe\x00\x00', 'utf-32-le'), (b'\x00\x00\xfe\xff', 'utf-32-be'),
                          (b'\xff\xfe', 'utf-16-le'), (b'\xfe\xff', 'utf-16-be')):
        if data.startswith(bom):
            return encoding
    # Metadata is ASCII and therefore valid in UTF-8 and Windows code pages.
    return 'latin-1'


def unpack_script(data):
    text = data.decode(marker_codec(data))
    match = re.search(r'(?m)^(?:#|//|\x27) ' + re.escape(MARKER) + r'(\{[^\r\n]+\})\s*\Z', text)
    if not match:
        return data, None, False
    try:
        meta = json.loads(match.group(1))
        size = meta['size']
        version = meta['version']
        if not isinstance(size, int) or not 0 < size <= MAX_SCRIPT_SIZE:
            raise ValueError('Invalid metadata size')
        if version is not None and not re.fullmatch(r'\d+(?:\.\d+)*', version):
            raise ValueError('Invalid metadata version')
        separator = meta['separator']
        if separator not in ('', '\n', '\r\n'):
            raise ValueError('Invalid metadata separator')
        prefix = text[:match.start()]
        if separator:
            if not prefix.endswith(separator):
                raise ValueError('Metadata separator changed')
            prefix = prefix[:-len(separator)]
        payload = prefix.encode(marker_codec(data))
        dirty = len(payload) != size or digest(payload) != meta['sha256']
        return payload, meta, dirty
    except (KeyError, TypeError, ValueError) as exc:
        raise ValueError('Повреждена отметка установленной версии: ' + str(exc))


def parse_version(value):
    if not isinstance(value, str):
        raise ValueError('Версия должна быть строкой, например "V1.02"')
    match = re.fullmatch(r'[vV]?([0-9]+(?:\.[0-9]+)*)', value.strip())
    if not match:
        raise ValueError('Неверная запись версии: ' + value)
    number = match.group(1)
    return version_key(int(part) for part in number.split('.')), 'V' + number


def source_text(payload, ext):
    if payload.startswith((b'\xff\xfe\x00\x00', b'\x00\x00\xfe\xff')):
        return payload.decode('utf-32')
    if payload.startswith((b'\xff\xfe', b'\xfe\xff')):
        return payload.decode('utf-16')
    if ext == '.py':
        encoding, _ = tokenize.detect_encoding(io.BytesIO(payload).readline)
        return payload.decode(encoding)
    try:
        return payload.decode('utf-8-sig')
    except UnicodeDecodeError:
        return payload.decode('cp1251')


def version_declarations(text, ext):
    """Read comments/literal constants as data; never execute a candidate."""
    comments, constants = [], []
    names = {'script_version', 'scriptversion', 'version', '__version__'}
    if ext == '.py':
        try:
            for token in tokenize.generate_tokens(io.StringIO(text).readline):
                if token.start[0] > 50:
                    break
                if token.type == tokenize.COMMENT:
                    comments.append(token.string[1:].strip())
        except (tokenize.TokenError, IndentationError, SyntaxError):
            pass  # An intact header may identify a broken installed script.
        try:
            nodes = ast.parse(text).body
        except SyntaxError:
            nodes = []
        for node in nodes:
            targets = node.targets if isinstance(node, ast.Assign) else [node.target] if isinstance(node, ast.AnnAssign) else []
            for target in targets:
                if not isinstance(target, ast.Name) or target.id.casefold() not in names:
                    continue
                if isinstance(node.value, ast.Constant) and isinstance(node.value.value, str):
                    constants.append((target.id, node.value.value))
                elif target.id.casefold() in {'script_version', 'scriptversion'}:
                    raise ValueError('SCRIPT_VERSION должна быть строковой константой')
    else:
        # Comments and string literals must not become false version declarations.
        in_block = False
        in_verbatim = False
        for line_number, line in enumerate(text.splitlines(), 1):
            if ext == '.vb':
                match = re.match(r"^\s*'\s*(.*)$", line)
                if match:
                    if line_number <= 50:
                        comments.append(match.group(1).strip())
                    continue
                match = re.match(r'(?i)^\s*(?:(?:Public|Private|Friend|Protected|Shared)\s+)*Const\s+(SCRIPT_VERSION|ScriptVersion|VERSION|__version__)\s+As\s+String\s*=\s*"([^"]*)"\s*(?:\x27.*)?$', line)
                if match:
                    constants.append((match.group(1), match.group(2)))
                continue

            # C#: strip comments while retaining literal string tokens. This
            # also prevents matching commented-out const declarations.
            code = []
            i = 0
            while i < len(line):
                if in_block:
                    end = line.find('*/', i)
                    fragment = line[i:] if end < 0 else line[i:end]
                    if line_number <= 50:
                        comments.append(fragment.strip().lstrip('*').strip())
                    if end < 0:
                        break
                    in_block = False
                    code.append(' ')
                    i = end + 2
                elif in_verbatim:
                    if line[i] == '"':
                        if i + 1 < len(line) and line[i + 1] == '"':
                            i += 2
                        else:
                            in_verbatim = False
                            i += 1
                    else:
                        i += 1
                elif line.startswith('//', i):
                    if line_number <= 50:
                        comments.append(line[i + 2:].strip())
                    break
                elif line.startswith('/*', i):
                    in_block = True
                    i += 2
                elif line.startswith('@"', i):
                    # Version constants use ordinary quoted strings.
                    code.append(' <verbatim-string> ')
                    in_verbatim = True
                    i += 2
                elif line[i] in ('"', "'"):
                    start, quote = i, line[i]
                    i += 1
                    while i < len(line):
                        if line[i] == '\\':
                            i += 2
                        elif line[i] == quote:
                            i += 1
                            break
                        else:
                            i += 1
                    code.append(line[start:i])
                else:
                    code.append(line[i])
                    i += 1
            code_line = ''.join(code)
            match = re.match(r'(?i)^\s*(?:(?:public|private|protected|internal|new|static|readonly)\s+)*(?:const\s+)?string\s+(SCRIPT_VERSION|ScriptVersion|VERSION|__version__)\s*=\s*"([^"]*)"\s*;', code_line)
            if match:
                constants.append((match.group(1), match.group(2)))

    headers, old_headers = [], []
    for comment in comments:
        match = re.fullmatch(r'(?i)SCRIPT_VERSION\s*:\s*(.*?)\s*', comment)
        if match:
            headers.append(('SCRIPT_VERSION в шапке', match.group(1)))
        else:
            match = re.fullmatch(r'(?i)(?:version|версия)\s*[:=]\s*([vV]?[0-9]+(?:\.[0-9]+)*)', comment)
            if match:
                old_headers.append(('версия в шапке', match.group(1)))
    declarations = headers + constants
    return declarations if declarations else old_headers


def internal_info(path, raw, catalog_entry=None):
    identity = script_identity(path)
    if not identity:
        raise ValueError('Неподдерживаемое расширение: ' + path)
    payload, meta, dirty = unpack_script(raw)
    # Only the GitHub comparison passes an entry. Exact published bytes already
    # went through the release checks; read the actual local header as well.
    # Never take this shortcut for a download, a different build or a dirty copy.
    declarations = None
    if catalog_entry and not dirty and digest(payload) == catalog_entry['sha256']:
        label = catalog_version(catalog_entry)
        prefix = {'.py': b'#', '.cs': b'//', '.vb': b"'"}[identity[0][1]]
        header = prefix + b' SCRIPT_VERSION: ' + label.encode('ascii')
        if header in payload[:8192].splitlines()[:10]:
            declarations = [('SCRIPT_VERSION в шапке', label)]
    if declarations is None:
        declarations = version_declarations(source_text(payload, identity[0][1]), identity[0][1])
    versions = [(where,) + parse_version(value) for where, value in declarations]
    if len({item[1] for item in versions}) > 1:
        raise ValueError('Разные версии внутри файла: ' + '; '.join(where + ' = ' + label for where, _, label in versions))
    if versions:
        _, version, label = versions[0]
        origin = 'внутри файла'
        if meta and meta['version'] and not dirty and parse_version(meta['version'])[0] != version:
            raise ValueError('Версия в коде не совпадает со служебной отметкой обновлятора')
    elif meta and meta['version']:
        version, label = parse_version(meta['version'])
        origin = 'отметка прежнего обновлятора'
    else:
        version, label, origin = None, 'нет версии', 'версия внутри не найдена'
    return dict(family=identity[0], version=version, label=label, payload=payload,
                meta=meta, dirty=dirty, origin=origin)


def pack_script(source, source_path):
    info = internal_info(source_path, source)
    payload, meta, dirty = info['payload'], info['meta'], info['dirty']
    if info['version'] is None:
        raise ValueError('Внутри источника нет версии: ' + source_path)
    if dirty:
        raise ValueError('В источнике устаревшая служебная отметка: ' + source_path)
    version = info['label'][1:]
    ext = info['family'][1]
    if ext == '.py':
        # Syntax only: do not execute code or import NX modules from the update.
        compile(payload, source_path, 'exec')
    codec = marker_codec(payload)
    text = payload.decode(codec)
    newline = '\r\n' if '\r\n' in text else '\n'
    prefix = {'.py': '#', '.cs': '//', '.vb': "'"}[ext]
    separator = '' if text.endswith('\n') else newline
    record = {'version': version, 'source': ntpath.basename(source_path), 'size': len(payload), 'sha256': digest(payload), 'separator': separator}
    comment = separator + prefix + ' ' + MARKER + json.dumps(record, ensure_ascii=True, separators=(',', ':')) + newline
    return payload + comment.encode(codec)


def installed_info(path, raw):
    info = internal_info(path, raw)
    identity = info['family'], info['version'], info['label']
    label = info['label']
    if info['dirty']:
        label += ' *'
    return identity, label, info['payload'], info['dirty']


def select_in_batch(row, action):
    """Bulk selection is deliberate, but local edits/source warnings stay manual."""
    if not row.get('eligible'):
        return False
    if action == 'installs':
        return row.get('operation') == 'install' and not row.get('source_issues')
    if action == 'updates' and row.get('operation') == 'update':
        unknown_local_version = row['identity'][1] is None
        return bool(row.get('checked') or (unknown_local_version and
                    not row.get('local_dirty') and not row.get('source_issues')))
    return False


def select_row(row, value):
    """Keep user intent independent of the native checkbox image/state."""
    if value and not row.get('eligible'):
        raise ValueError('Этот файл нельзя отметить.\n' + row['status'])
    row['selected'] = bool(value)


def displayed_status(row):
    return ('Выбрано — ' if row.get('selected') else '') + row['status']


def result_values(row):
    return (", ".join(row['titles']), ntpath.basename(row['path']),
            row.get('installed_label', '—'), row.get('available_label', '—'), displayed_status(row))


def result_sort_key(row, column):
    value = result_values(row)[column]
    if column in (2, 3):
        # Dirty installed files display a trailing '*'; compare only the version.
        try:
            return (0, parse_version(value.rstrip(' *'))[0], '')
        except ValueError:
            return (1, (), value.casefold())
    # The temporary 'Выбрано' prefix is not part of the file's update status.
    return (row['status'] if column == 4 else value).casefold()


def folder_identity(folder):
    info = os.stat(folder)
    if not os.path.isdir(folder):
        raise ValueError('Рабочая папка не найдена: ' + folder)
    return path_key(os.path.realpath(folder)), info.st_dev, info.st_ino


class WorkingFolderError(ValueError):
    """The user can fix the destination directly from the catalog."""


def check_working_folder(folder, require_write=False):
    if not folder:
        raise WorkingFolderError('Выберите папку для скриптов.')
    try:
        with os.scandir(folder) as entries:
            next(entries, None)
        if require_write:
            if os.name == 'nt':
                # Ask for directory FILE_ADD_FILE access without creating a probe file.
                k = ctypes.WinDLL('kernel32', use_last_error=True)
                k.CreateFileW.argtypes = (S, U32, U32, P, U32, U32, P)
                k.CreateFileW.restype = P
                k.CloseHandle.argtypes = (P,)
                handle = k.CreateFileW(folder, 2, 7, None, 3, 0x02000000, None)
                if handle == P(-1).value:
                    raise ctypes.WinError(ctypes.get_last_error())
                k.CloseHandle(handle)
            elif not os.access(folder, os.W_OK | os.X_OK):
                raise PermissionError(folder)
    except PermissionError as exc:
        raise WorkingFolderError('Нет прав на ' + ('запись в папку' if require_write else 'чтение папки') +
                                 ':\n' + folder) from exc
    except OSError as exc:
        raise WorkingFolderError('Папка скриптов недоступна:\n' + folder) from exc


def installation_conflict(path):
    # Also detect case-insensitive collisions in portable tests / mixed shares.
    name = os.path.basename(path).casefold()
    with os.scandir(os.path.dirname(path)) as entries:
        return any(entry.name.casefold() == name for entry in entries)


def scan_settings(settings, cancelled):
    if settings.get('source_type', 'github') == 'github':
        return scan_github(settings, cancelled)
    buttons = configured_buttons(settings, cancelled)
    if cancelled.is_set():
        return []
    return scan(buttons, settings['update_folder'], settings['update_recursive'], cancelled,
                working_folder=settings['working_folder'], exclude_files=settings['exclude_files'])


def scan(buttons, folder, recursive, cancelled, working_folder=None, exclude_files=(), allowed=None):
    index = defaultdict(list)
    for source in iter_scripts(folder, recursive, cancelled, include_empty=True):
        if allowed is not None and script_identity(source)[0] not in allowed:
            continue
        if excluded_script(source, exclude_files):
            continue
        try:
            if excluded_script(stable_script_name(source), exclude_files):
                continue
        except ValueError:
            pass  # Show invalid Windows names as disabled rows, rather than hiding them.
        index[script_identity(source)[0]].append(source)
    result = []
    cache = {}
    self_path = path_key(os.path.abspath(__file__)) if '__file__' in globals() else ''
    for button in buttons:
        if cancelled.is_set():
            return []
        base = dict(button, identity=script_identity(button['path']), operation='update')
        row = dict(base, new_path='', eligible=False, checked=False, status='', installed_label='—', available_label='—')
        try:
            if path_key(os.path.abspath(base['path'])) == self_path:
                raise ValueError('Сам обновлятор сейчас запущен — пропущен')
            raw = read_script(base['path'])
            identity, label, current_payload, dirty = installed_info(base['path'], raw)
            base['identity'] = identity
            row = choose_candidate(base, index[identity[0]], cancelled, cache)
            row.update(installed_label=label, target_hash=digest(raw), local_dirty=dirty)
            if not row['new_path']:
                result.append(row)
                continue
            if row['eligible']:
                source = read_script(row['new_path'])
                if digest(source) != row['source_hash']:
                    raise ValueError('Источник изменился во время проверки. Повторите проверку каталога')
                ready = pack_script(source, row['new_path'])
                source_payload = unpack_script(ready)[0]
                same_version = row['available_version'] == identity[1]
                if source_payload == current_payload and same_version:
                    row.update(status='Установлена эта версия', eligible=False, checked=False)
                elif same_version:
                    row.update(status='Та же версия, другой код — вручную', checked=False)
                elif dirty:
                    row.update(status='Новая версия; местные правки — вручную', checked=False)
        except OSError as exc:
            row.update(status='Файл недоступен: ' + str(exc), eligible=False, checked=False)
        except Exception as exc:
            row.update(status=str(exc), eligible=False, checked=False)
        result.append(row)
    if not working_folder or cancelled.is_set():
        return [] if cancelled.is_set() else result

    working_folder = os.path.abspath(working_folder)
    root_identity = folder_identity(working_folder)
    # A broken/unreadable local script still counts as present. Never create a duplicate.
    present = {script_identity(button['path'])[0] for button in buttons}
    additions = []
    for family in sorted(set(index) - present):
        if cancelled.is_set():
            return []
        group = dict(path=working_folder, identity=(family, None, 'нет версии'),
                     titles=[ntpath.basename(index[family][0])], operation='install')
        row = choose_candidate(group, index[family], cancelled, cache)
        row.update(installed_label='Не установлен', checked=False, root_identity=root_identity)
        try:
            name = stable_script_name(row['new_path'] or index[family][0])
            row.update(path=os.path.join(working_folder, name), titles=[SCRIPT_LABELS.get(name.casefold(), name)])
            if installation_conflict(row['path']):
                raise ValueError('Имя занято файлом или папкой; установка заблокирована')
            if row['eligible']:
                source = read_script(row['new_path'])
                if digest(source) != row['source_hash']:
                    raise ValueError('Источник изменился во время проверки. Повторите проверку каталога')
                pack_script(source, row['new_path'])
                row['status'] = ('Есть источники с ошибкой — выбор вручную'
                                 if row.get('source_issues') else 'установка')
        except Exception as exc:
            row.update(status=str(exc), eligible=False)
        row['status'] = 'Новый скрипт — ' + row['status']
        additions.append(row)
    return [] if cancelled.is_set() else additions + result


def write_checked(stream, data):
    stream.seek(0)
    remaining = memoryview(data)
    while remaining:
        count = stream.write(remaining)
        if not count:
            raise OSError('Не удалось записать файл полностью.')
        remaining = remaining[count:]
    stream.truncate(len(data))
    stream.flush()
    os.fsync(stream.fileno())
    stream.seek(0)
    if stream.read(len(data) + 1) != data:
        raise OSError('Проверка записанного файла не пройдена.')


def validate_raw_url(url, manifest=False):
    """Only this public repository; a manifest cannot change the trusted origin."""
    if not isinstance(url, str) or any(ord(c) < 32 for c in url):
        raise ValueError('Недопустимый адрес GitHub')
    parts = urllib.parse.urlsplit(url)
    if (parts.scheme != 'https' or parts.netloc != 'raw.githubusercontent.com'
            or parts.query or parts.fragment or not url.startswith(RAW_ROOT)):
        raise ValueError('Разрешён только Raw HTTPS этого репозитория: ' + RAW_ROOT)
    relative = url[len(RAW_ROOT):]
    if manifest:
        if relative != 'manifest.json':
            raise ValueError('Укажите постоянный адрес manifest.json')
    else:
        validate_remote_path(relative)
    return url


def validate_remote_path(path, category=None):
    if not isinstance(path, str) or len(path) > 240:
        raise ValueError('Недопустимый путь в manifest')
    parts = path.split('/')
    if (len(parts) != 2 or parts[0] not in ('scripts', 'config', 'templates')
            or any(not p or p in ('.', '..') for p in parts)
            or any(ord(c) < 32 or c in '\\:%?#' for c in path)):
        raise ValueError('Недопустимый путь в manifest: ' + path)
    if category is not None and parts[0] != category:
        raise ValueError('Неверный каталог в manifest: ' + path)
    validate_leaf(parts[1])
    return path


def validate_leaf(name):
    if (not isinstance(name, str) or not name or len(name) > 180
            or name != name.strip() or name.endswith('.')
            or name in ('.', '..') or any(ord(c) < 32 or c in '<>:"/\\|?*' for c in name)):
        raise ValueError('Недопустимое имя файла')
    base = name.split('.')[0].upper()
    if base in {'CON', 'PRN', 'AUX', 'NUL', 'CONIN$', 'CONOUT$'} or re.fullmatch(r'(COM|LPT)[1-9¹²³]', base):
        raise ValueError('Зарезервированное имя Windows: ' + name)
    return name


def check_cancelled(cancelled):
    if cancelled is not None and cancelled.is_set():
        raise RuntimeError('Проверка отменена')


class _RepositoryRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, fp, code, message, headers, url):
        validate_raw_url(url, manifest=url == DEFAULT_MANIFEST_URL)
        return super().redirect_request(request, fp, code, message, headers, url)


def _read_http_body(read, declared, limit, cancelled):
    if declared is not None and (not declared.isdecimal() or int(declared) > limit):
        raise ValueError('Файл превышает разрешённый размер')
    chunks, size = [], 0
    while True:
        check_cancelled(cancelled)
        chunk = read(min(65536, limit + 1 - size))
        if not chunk:
            break
        chunks.append(chunk)
        size += len(chunk)
        if size > limit:
            raise ValueError('Файл превышает разрешённый размер')
    data = b''.join(chunks)
    if declared is not None and len(data) != int(declared):
        raise ValueError('Загрузка получена не полностью')
    if not data:
        raise ValueError('Получен пустой файл')
    return data


def _download_bytes_winhttp(url, limit, cancelled=None):
    """Retry with Windows certificate-chain validation, never an unverified SSL context."""
    validate_raw_url(url, manifest=url == DEFAULT_MANIFEST_URL)
    check_cancelled(cancelled)
    api = ctypes.WinDLL('winhttp', use_last_error=True)
    # Fixed-width DWORD and pointer-sized handles also cover 64-bit NX.
    D, H, P = ctypes.c_uint32, ctypes.c_void_p, ctypes.c_wchar_p
    WINHTTP_OPTION_SECURE_PROTOCOLS = 84

    def bind(name, result, *args):
        function = getattr(api, name)
        function.restype, function.argtypes = result, args
        return function

    open_session = bind('WinHttpOpen', H, P, D, P, P, D)
    set_timeouts = bind('WinHttpSetTimeouts', ctypes.c_int, H,
                        ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int)
    set_option = bind('WinHttpSetOption', ctypes.c_int, H, D, H, D)
    connect = bind('WinHttpConnect', H, H, P, ctypes.c_ushort, D)
    open_request = bind('WinHttpOpenRequest', H, H, P, P, P, P, ctypes.POINTER(P), D)
    send = bind('WinHttpSendRequest', ctypes.c_int, H, P, D, H, D, D, ctypes.c_size_t)
    receive = bind('WinHttpReceiveResponse', ctypes.c_int, H, H)
    query = bind('WinHttpQueryHeaders', ctypes.c_int, H, D, P, H,
                 ctypes.POINTER(D), ctypes.POINTER(D))
    read = bind('WinHttpReadData', ctypes.c_int, H, H, D, ctypes.POINTER(D))
    close = bind('WinHttpCloseHandle', ctypes.c_int, H)

    def required(result, operation):
        if not result:
            error = ctypes.get_last_error()
            if error in (12037, 12038, 12045, 12057, 12157, 12169, 12170, 12175):
                raise OSError('Windows не подтвердила сертификат HTTPS (WinHTTP {}).\n'
                              'Администратору ПК нужно проверить дату, доверенные сертификаты '
                              'и проверку HTTPS антивирусом или корпоративным прокси.'.format(error))
            raise OSError('{}: код ошибки Windows {}'.format(operation, error))
        return result

    with ExitStack() as handles:
        # System/per-user proxy configuration; supported by Windows 8.1 and newer.
        session = required(open_session('NXOpen-Scripts-Updater/' + SCRIPT_VERSION,
                                        4, None, None, 0), 'WinHttpOpen')
        handles.callback(close, session)
        timeout = HTTP_TIMEOUT * 1000
        required(set_timeouts(session, timeout, timeout, timeout, timeout), 'WinHttpSetTimeouts')
        # TLS 1.2 works on Windows 10/11 without enabling obsolete TLS/SSL versions.
        protocols = D(0x800)  # WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2
        required(set_option(session, WINHTTP_OPTION_SECURE_PROTOCOLS,
                            ctypes.byref(protocols), ctypes.sizeof(protocols)),
                 'WinHttpSetOption(TLS)')
        parts = urllib.parse.urlsplit(url)
        connection = required(connect(session, parts.hostname, 443, 0), 'WinHttpConnect')
        handles.callback(close, connection)
        request = required(open_request(connection, 'GET', parts.path, None, None, None,
                                        0x800000), 'WinHttpOpenRequest')  # WINHTTP_FLAG_SECURE
        handles.callback(close, request)
        # Do not let WinHTTP follow a redirect before the repository URL can be checked.
        # These permanent Raw URLs need no redirects; any 30x response is rejected below.
        redirects = D(0)  # WINHTTP_OPTION_REDIRECT_POLICY_NEVER
        required(set_option(request, 88, ctypes.byref(redirects), ctypes.sizeof(redirects)),
                 'WinHttpSetOption(redirects)')
        headers = 'Accept: application/octet-stream\r\nCache-Control: no-cache\r\n'
        check_cancelled(cancelled)
        required(send(request, headers, len(headers), None, 0, 0, 0), 'WinHttpSendRequest')
        check_cancelled(cancelled)
        required(receive(request, None), 'WinHttpReceiveResponse')
        status, length = D(), D(ctypes.sizeof(D))
        required(query(request, 19 | 0x20000000, None, ctypes.byref(status),
                       ctypes.byref(length), None), 'WinHttpQueryHeaders(status)')
        if status.value != 200:
            raise ValueError('HTTP ' + str(status.value))
        content_length = ctypes.create_unicode_buffer(64)
        length = D(ctypes.sizeof(content_length))
        if query(request, 5, None, content_length, ctypes.byref(length), None):
            declared = content_length.value
        elif ctypes.get_last_error() == 12150:  # ERROR_WINHTTP_HEADER_NOT_FOUND
            declared = None
        else:
            required(False, 'WinHttpQueryHeaders(Content-Length)')
        buffer = ctypes.create_string_buffer(65536)

        def read_chunk(count):
            received = D()
            required(read(request, buffer, count, ctypes.byref(received)), 'WinHttpReadData')
            return buffer.raw[:received.value]

        return _read_http_body(read_chunk, declared, limit, cancelled)


def download_bytes(url, limit, cancelled=None):
    validate_raw_url(url, manifest=url == DEFAULT_MANIFEST_URL)
    check_cancelled(cancelled)
    request = urllib.request.Request(url, headers={
        'User-Agent': 'NXOpen-Scripts-Updater/' + SCRIPT_VERSION,
        'Accept': 'application/octet-stream', 'Cache-Control': 'no-cache',
    })
    opener = urllib.request.build_opener(
        _RepositoryRedirect(), urllib.request.HTTPSHandler(context=ssl.create_default_context()))
    try:
        with opener.open(request, timeout=HTTP_TIMEOUT) as response:
            validate_raw_url(response.geturl(), manifest=url == DEFAULT_MANIFEST_URL)
            if response.status != 200:
                raise ValueError('HTTP ' + str(response.status))
            return _read_http_body(response.read, response.headers.get('Content-Length'), limit, cancelled)
    except Exception as exc:
        certificate_error = (isinstance(exc, ssl.SSLCertVerificationError) or
                             isinstance(getattr(exc, 'reason', None), ssl.SSLCertVerificationError))
        if os.name == 'nt' and certificate_error:
            check_cancelled(cancelled)
            try:
                return _download_bytes_winhttp(url, limit, cancelled)
            except Exception as windows_exc:
                raise OSError('Не удалось загрузить ' + url + '\nPython NX: ' + str(exc) +
                              '\nЗагрузка через Windows: ' + str(windows_exc)) from windows_exc
        raise OSError('Не удалось загрузить ' + url + '\n' + str(exc)) from exc


def _unique_json_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError('Повторный ключ JSON: ' + key)
        result[key] = value
    return result


def _manifest_digest(value):
    if not isinstance(value, str) or not re.fullmatch('[0-9a-f]{64}', value):
        raise ValueError('В manifest нужен SHA-256 из 64 строчных шестнадцатеричных знаков')
    return value


def _release_version(value):
    if not isinstance(value, str) or not re.fullmatch(r'V[1-9][0-9]*(?:\.[0-9]{2,})?', value):
        raise ValueError('Версия manifest должна иметь вид V1, V1.01, V1.10')
    return parse_version(value)[0]


def catalog_version(entry):
    """Keep the base field readable by older clients during self-update.

    A patch release uses version=V1.25 and release_version=V1.25.01.
    validate_manifest requires V1.20 before such journals can be installed.
    """
    base = entry.get('version')
    _release_version(base)
    if 'release_version' not in entry:
        return base
    release = entry['release_version']
    if (base.count('.') != 1 or not isinstance(release, str)
            or not re.fullmatch(re.escape(base) + r'\.[0-9]{2,}', release)
            or parse_version(release)[0] <= parse_version(base)[0]):
        raise ValueError('release_version должна продолжать version ненулевым суффиксом: V1.25 → V1.25.01')
    return release


def validate_manifest(data):
    if not isinstance(data, bytes) or len(data) > MAX_MANIFEST_SIZE:
        raise ValueError('Недопустимый размер manifest')
    manifest = json.loads(data.decode('utf-8-sig'), object_pairs_hook=_unique_json_object,
                          parse_constant=lambda value: (_ for _ in ()).throw(ValueError('Недопустимый JSON: ' + value)))
    if not isinstance(manifest, dict) or type(manifest.get('schema_version')) is not int or manifest['schema_version'] != 1:
        raise ValueError('Этот формат manifest не поддерживается. Обновите апдейтер вручную по README.')
    _release_version(manifest.get('min_updater_version'))
    scripts = manifest.get('scripts')
    if not isinstance(scripts, list) or not 1 <= len(scripts) <= 200:
        raise ValueError('В manifest нужен список от 1 до 200 скриптов')
    identities, targets = set(), set()
    for entry in scripts:
        if not isinstance(entry, dict):
            raise ValueError('Неверная запись скрипта в manifest')
        filename = validate_leaf(entry.get('file'))
        if stable_script_name(filename) != filename:
            raise ValueError('Основной файл должен иметь постоянное имя без версии: ' + filename)
        identity = filename.rsplit('.', 1)[0]
        if entry.get('id') != identity or identity.casefold() in identities:
            raise ValueError('Повторный или неверный id в manifest: ' + identity)
        identities.add(identity.casefold())
        for key in ('name', 'description'):
            value = entry.get(key)
            if not isinstance(value, str) or not value.strip() or len(value) > 500 or any(ord(c) < 32 for c in value):
                raise ValueError('В manifest нужно короткое текстовое поле ' + key)
        catalog_version(entry)
        if 'release_version' in entry:
            if _release_version(manifest['min_updater_version']) < (1, 20):
                raise ValueError('Для release_version требуется min_updater_version не ниже V1.20')
            if identity.casefold() == UPDATER_ID:
                raise ValueError('Версия самого апдейтера должна оставаться доступной старым клиентам без release_version')
        validate_remote_path(entry.get('path'), 'scripts')
        if entry['path'] != 'scripts/' + filename:
            raise ValueError('Путь скрипта не соответствует его имени: ' + filename)
        _manifest_digest(entry.get('sha256'))
        companions = []
        config = entry.get('config')
        if config is not None:
            if not isinstance(config, dict):
                raise ValueError('Неверное описание INI')
            validate_remote_path(config.get('path'), 'config')
            validate_leaf(config.get('file'))
            if not config['file'].endswith('.ini') or not config['path'].endswith('.example.ini'):
                raise ValueError('Для INI требуется отдельный .example.ini')
            companions.append(config)
        additions = entry.get('install_files', [])
        if not isinstance(additions, list) or len(additions) > 1:
            raise ValueError('Неверный список начальных файлов')
        for extra in additions:
            if (identity != 'NX_Number_Program_Folders' or not isinstance(extra, dict)
                    or extra.get('file') != 'NX_Numbering_Register_v1.0.xlsx'
                    or extra.get('path') != 'templates/NX_Numbering_Register_v1.0.xlsx'
                    or extra.get('location') != 'numbering_data' or config is None):
                raise ValueError('Недопустимый шаблон начальных данных')
            companions.append(extra)
        for companion in companions:
            location = companion.get('location')
            if location not in ('script', 'numbering_data'):
                raise ValueError('Недопустимая папка назначения в manifest')
            if location == 'numbering_data' and identity != 'NX_Number_Program_Folders':
                raise ValueError('Папка реестра разрешена только для нумератора')
            _manifest_digest(companion.get('sha256'))
            target = (location, companion['file'].casefold())
            if target in targets:
                raise ValueError('Несколько записей пытаются установить один файл настроек')
            targets.add(target)
    return manifest


def scan_github(settings, cancelled, fetcher=None, self_path=None):
    fetcher = fetcher or download_bytes
    raw = fetcher(validate_raw_url(settings['manifest_url'], manifest=True), MAX_MANIFEST_SIZE, cancelled)
    manifest = validate_manifest(raw)
    current_updater = parse_version(SCRIPT_VERSION)[0]
    need_updater = parse_version(manifest['min_updater_version'])[0] > current_updater
    root = os.path.abspath(settings['working_folder'])
    root_id = folder_identity(root)
    running = os.path.abspath(self_path) if self_path else None
    self_path = running or os.path.abspath(__file__)
    local, result, additions = defaultdict(list), [], []
    for path in iter_scripts(root, settings['working_recursive'], cancelled, include_empty=True):
        family = script_identity(path)[0]
        if family[0] != UPDATER_ID and excluded_script(path, settings['exclude_files']):
            continue
        local[family].append(path)
    for entry in manifest['scripts']:
        check_cancelled(cancelled)
        family = script_identity(entry['file'])[0]
        if family[0] != UPDATER_ID and excluded_script(entry['file'], settings['exclude_files']):
            continue
        paths = local.get(family, [])
        # A separate destination must never install a second updater or redirect
        # a self-update away from the journal attached to the NX button.
        if (family[0] == UPDATER_ID and running and script_identity(running)
                and script_identity(running)[0] == family
                and path_key(os.path.dirname(running)) != path_key(root)):
            paths = [running]
        path = paths[0] if paths else os.path.join(root, entry['file'])
        row = dict(path=path, new_path=RAW_ROOT + entry['path'], remote=entry,
                   operation='update' if paths else 'install', origin='github',
                   identity=(family, None, 'нет версии'), titles=[entry['name']],
                   installed_label='Не установлен', available_label=catalog_version(entry),
                   available_version=parse_version(catalog_version(entry))[0], source_hash=entry['sha256'],
                   status='', eligible=True, checked=False, source_issues=[], root_identity=root_id,
                   is_self=path_key(path) == path_key(self_path))
        try:
            if len(paths) > 1:
                raise ValueError('Несколько рабочих файлов одного скрипта; оставьте один рабочий путь: ' + ' | '.join(paths))
            if paths:
                before = read_script(path)
                info = internal_info(path, before, catalog_entry=entry)
                row.update(identity=(family, info['version'], info['label']),
                           installed_label=info['label'] + (' *' if info['dirty'] else ''),
                           target_hash=digest(before), local_dirty=info['dirty'])
                current, available = info['version'], row['available_version']
                if current is None:
                    row['status'] = 'Нет версии на ПК — выбор вручную'
                elif current > available:
                    row.update(status='На ПК более новая версия', eligible=False)
                elif current == available:
                    if digest(info['payload']) == entry['sha256']:
                        row.update(status='Установлена эта версия', eligible=False)
                    else:
                        row['status'] = 'Та же версия, другой код — вручную'
                elif info['dirty']:
                    row['status'] = 'Новая версия; местные правки — вручную'
                elif info['meta'] is None:
                    row['status'] = 'Новая версия; происхождение локального кода не подтверждено — вручную'
                else:
                    row.update(status='Новая версия', checked=not row['is_self'])
            else:
                if installation_conflict(path):
                    raise ValueError('Имя занято файлом или папкой')
                row['status'] = 'Новый скрипт — установка'
            if (paths and entry['id'] == 'NX_Number_Program_Folders'
                    and current == available and not row['eligible']
                    and _numbering_files_missing(entry, path)):
                row.update(status='Нужна настройка данных нумерации — выбор вручную', eligible=True, checked=False)
            if need_updater and family[0] != UPDATER_ID:
                row.update(status='Сначала обновите апдейтер до ' + manifest['min_updater_version'],
                           eligible=False, checked=False)
            if row['is_self'] and row['eligible']:
                row['status'] += '; апдейтер заменяется после закрытия окна'
        except Exception as exc:
            row.update(status=str(exc), eligible=False, checked=False)
        (result if paths else additions).append(row)
    return additions + result


def _verified_download(record, limit, fetcher):
    raw = fetcher(RAW_ROOT + record['path'], limit, None)
    if not isinstance(raw, bytes) or not raw or len(raw) > limit or digest(raw) != record['sha256']:
        raise ValueError('SHA-256 или размер не совпадает с manifest: ' + record['path'] +
                         '\nРабочие файлы не изменены. Выполните проверку заново.')
    return raw


def _companion_target(record, script_path):
    return os.path.abspath(os.path.join(os.path.dirname(script_path), record['file']))


def _numbering_registry(ini_path, raw):
    values = config_section(config_parser(raw), 'Numbering')
    name = values.get('registryfile', '').strip()
    if not name or ntpath.splitext(name)[1].casefold() != '.xlsx':
        raise ValueError('В INI нумерации нужен RegistryFile с именем Excel .xlsx: ' + ini_path)
    return os.path.abspath(os.path.join(os.path.dirname(ini_path), name))


def _data_snapshot(path, limit=MAX_SCRIPT_SIZE):
    _reject_link(path)
    with open_replace_guard(path) as stream:
        raw = stream.read(limit + 1)
    if len(raw) > limit:
        raise ValueError('Файл нумерации слишком большой: ' + path)
    return raw, dict(path=os.path.abspath(path), sha256=digest(raw))


def _numbering_files_missing(entry, script_path):
    config = entry.get('config')
    if config is None:
        return False
    ini = _companion_target(config, script_path)
    if not os.path.isfile(ini):
        return True
    try:
        raw, _ = _data_snapshot(ini, MAX_CONFIG_SIZE)
        _numbering_values(raw)
        return not os.path.isfile(_numbering_registry(ini, raw))
    except (OSError, ValueError, configparser.Error):
        return True  # Data errors must not disable a script update.


def _relocated_numbering_ini(raw, filename):
    # Retain comments, encoding marker and all settings except the relocated path.
    text = raw.decode('utf-8-sig')
    section, result = '', []
    for line in text.splitlines(keepends=True):
        stripped = line.strip()
        if stripped.startswith('[') and stripped.endswith(']'):
            section = stripped[1:-1].strip().casefold()
        if section == 'numbering' and '=' in line and line.split('=', 1)[0].strip().casefold() == 'registryfile':
            ending = line[len(line.rstrip('\r\n')):]
            line = line.split('=', 1)[0] + '=' + filename + ending
        result.append(line)
    return ''.join(result).encode('utf-8-sig' if raw.startswith(b'\xef\xbb\xbf') else 'utf-8')


def _numbering_jobs(row, fetcher):
    config = row['remote'].get('config')
    if config is None:
        return []
    ini = _companion_target(config, row['path'])
    folder = os.path.dirname(ini)
    old_ini = os.path.abspath(os.path.join(NUMBERING_DATA_FOLDER, config['file']))
    local_raw, local_guard = _data_snapshot(ini, MAX_CONFIG_SIZE) if os.path.lexists(ini) else (None, None)
    local_book = _numbering_registry(ini, local_raw) if local_raw is not None else None
    if local_book and os.path.isfile(local_book):
        return []  # Existing settings and history are never replaced or downloaded.

    if path_key(old_ini) != path_key(ini) and os.path.lexists(old_ini):
        old_raw, old_guard = _data_snapshot(old_ini, MAX_CONFIG_SIZE)
        old_book = _numbering_registry(old_ini, old_raw)
        # A running old journal holds this lock until both registry writes finish.
        guards = [old_guard]
        if os.path.lexists(old_book + '.lock'):
            _, lock_guard = _data_snapshot(old_book + '.lock')
            guards.append(lock_guard)
        if not os.path.isfile(old_book):
            raise ValueError('Не найден прежний Excel-реестр. Восстановите историю, пустой файл не будет скачан:\n' + old_book)
        book_raw, book_guard = _data_snapshot(old_book)
        guards.append(book_guard)
        target_book = os.path.join(folder, os.path.basename(old_book))
        if local_raw is not None:
            local_values = config_section(config_parser(local_raw), 'Numbering')
            old_values = config_section(config_parser(old_raw), 'Numbering')
            if (path_key(local_book) != path_key(target_book)
                    or any(local_values.get(key) != old_values.get(key) for key in ('prefix', 'startnumber', 'endnumber'))):
                raise ValueError('Путь реестра или диапазон в новом INI отличается от прежнего. Восстановите свой реестр:\n' + local_book)
            guards.append(local_guard)
        jobs = []
        if os.path.lexists(target_book):
            target_raw, target_guard = _data_snapshot(target_book)
            if target_raw != book_raw:
                raise ValueError('В новой и прежней папках разные Excel-реестры. Укажите нужный реестр в INI:\n' + ini)
            guards.append(target_guard)
        else:
            jobs.append(dict(path=target_book, data=book_raw, expected=None, create=True, is_self=False, read_guards=guards))
        if local_raw is None:
            ini_raw = old_raw if _numbering_registry(ini, old_raw) == target_book else _relocated_numbering_ini(old_raw, os.path.basename(target_book))
            jobs.append(dict(path=ini, data=ini_raw, expected=None, create=True, is_self=False, read_guards=guards))
        return jobs

    if local_raw is not None:
        raise ValueError('Не найден Excel-реестр из INI. Восстановите историю; пустой файл не будет скачан:\n' + local_book)
    raise ValueError('Не найдены настройки нумерации. Подключите существующий Excel-реестр '
                     'или выберите новую нумерацию:\n' + folder)


def _numbering_values(raw):
    # Match the journal's UTF-8 settings and Int32 range, without guessing a range.
    raw.decode('utf-8-sig')
    values = config_section(config_parser(raw), 'Numbering')
    if set(values) != {'prefix', 'startnumber', 'endnumber', 'registryfile'}:
        raise ValueError('В INI нужны только Prefix, StartNumber, EndNumber и RegistryFile в [Numbering].')
    _numbering_range(values['prefix'], values['startnumber'], values['endnumber'])
    return values


def _numbering_range(prefix, start, end):
    prefix, start, end = str(prefix).strip(), str(start).strip(), str(end).strip()
    if not re.fullmatch(r'[A-Z]{1,8}', prefix):
        raise ValueError('Prefix: от 1 до 8 заглавных латинских букв, например O.')
    if (not re.fullmatch(r'[0-9]{1,10}', start) or not re.fullmatch(r'[0-9]{1,10}', end)
            or not 1 <= int(start) <= int(end) <= 2147483647):
        raise ValueError('Укажите свой диапазон: целые положительные числа, начало не больше конца.')
    return prefix, str(int(start)), str(int(end))


def _validate_numbering_book(raw):
    """Check the register sheet/headers, keeping every workbook byte unchanged."""
    ns = '{http://schemas.openxmlformats.org/spreadsheetml/2006/main}'
    rel = '{http://schemas.openxmlformats.org/officeDocument/2006/relationships}id'
    headers = ('Имя папки', 'Номер', 'Проект', 'Полный путь проекта', 'Дата и время',
               'Прежнее имя', 'Состояние', 'ID записи', 'Примечание')
    try:
        with zipfile.ZipFile(io.BytesIO(raw)) as book:
            if sum(item.file_size for item in book.infolist()) > MAX_BATCH_SIZE:
                raise ValueError('Слишком большой распакованный Excel-реестр.')

            def xml(name):
                data = book.read(name)
                if b'<!DOCTYPE' in data.upper() or b'<!ENTITY' in data.upper():
                    raise ValueError('Неподдерживаемая структура XML.')
                return ET.fromstring(data)

            workbook = xml('xl/workbook.xml')
            props = workbook.find(ns + 'workbookPr')
            if props is not None and props.get('date1904', '').lower() in ('1', 'true'):
                raise ValueError('Нужна книга с системой дат 1900.')
            sheets = [s for s in workbook.findall(ns + 'sheets/' + ns + 'sheet') if s.get('name') == 'Реестр']
            if len(sheets) != 1:
                raise ValueError('Не найден лист «Реестр».')
            links = [r for r in xml('xl/_rels/workbook.xml.rels') if r.get('Id') == sheets[0].get(rel)]
            if len(links) != 1 or links[0].get('TargetMode', '').lower() == 'external':
                raise ValueError('Не найден внутренний лист реестра.')
            target = links[0].get('Target', '').replace('\\', '/')
            name = posixpath.normpath(target.lstrip('/') if target.startswith('/') else 'xl/' + target)
            sheet = xml(name)
            shared = []
            if 'xl/sharedStrings.xml' in book.namelist():
                shared = [''.join(t.text or '' for t in si.iter(ns + 't')) for si in xml('xl/sharedStrings.xml')]
            found = {}
            for cell in sheet.findall(ns + 'sheetData/' + ns + "row[@r='1']/" + ns + 'c'):
                if cell.find(ns + 'f') is not None:
                    raise ValueError('Формула вместо заголовка реестра.')
                value = cell.findtext(ns + 'v', '')
                if cell.get('t') == 's':
                    value = shared[int(value)]
                elif cell.get('t') == 'inlineStr':
                    value = ''.join(t.text or '' for t in cell.iter(ns + 't'))
                found[cell.get('r')] = value
            if tuple(found.get(chr(65 + col) + '1', '') for col in range(9)) != headers:
                raise ValueError('Столбцы не соответствуют формату реестра нумерации.')
    except (KeyError, IndexError, ET.ParseError, zipfile.BadZipFile, RuntimeError) as exc:
        raise ValueError('Не удалось прочитать Excel-реестр: ' + str(exc)) from exc


def prepare_numbering_setup(row, mode, registry_path='', prefix='', start='', end='', fetcher=None):
    """An explicit, separate data transaction. Never replaces an existing workbook."""
    if mode not in ('existing', 'new'):
        raise ValueError('Выберите существующий реестр или новую нумерацию.')
    fetcher = fetcher or download_bytes
    config = row['remote']['config']
    ini = _companion_target(config, row['path'])
    folder = os.path.dirname(ini)
    raw, guard = _data_snapshot(ini, MAX_CONFIG_SIZE) if os.path.lexists(ini) else (None, None)
    if raw is not None:
        values = _numbering_values(raw)
        prefix, start, end = values['prefix'], values['startnumber'], values['endnumber']
    prefix, start, end = _numbering_range(prefix, start, end)
    jobs, dependencies = [], []
    if mode == 'existing':
        registry_path = registry_path.strip()
        if not registry_path or not os.path.isabs(registry_path) or ntpath.splitext(registry_path)[1].lower() != '.xlsx':
            raise ValueError('Выберите существующий Excel-реестр .xlsx с полным путём.')
        registry_path = os.path.abspath(registry_path)
        book, book_guard = _data_snapshot(registry_path)
        _validate_numbering_book(book)
        dependencies.append(book_guard)
        if os.path.lexists(registry_path + '.lock'):
            _, lock_guard = _data_snapshot(registry_path + '.lock')
            dependencies.append(lock_guard)
    else:
        additions = row['remote'].get('install_files', [])
        if raw is not None and os.path.lexists(_numbering_registry(ini, raw)):
            raise ValueError('В INI уже указан существующий реестр. Новая нумерация не заменяет историю.')
        if len(additions) != 1:
            raise ValueError('В каталоге отсутствует шаблон Excel-реестра.')
        registry_path = _companion_target(additions[0], row['path'])
        if any(os.path.lexists(registry_path + suffix) for suffix in ('', '.bak', '.lock')):
            raise ValueError('В папке уже есть реестр или следы прежней нумерации. Подключите/восстановите историю.')
        book = _verified_download(additions[0], MAX_SCRIPT_SIZE, fetcher)
        _validate_numbering_book(book)
        jobs.append(dict(path=registry_path, data=book, expected=None, create=True, is_self=False))
    filename = os.path.basename(registry_path) if path_key(os.path.dirname(registry_path)) == path_key(folder) else registry_path
    if raw is None:
        template = _verified_download(config, MAX_CONFIG_SIZE, fetcher)
        _numbering_values(template)
        # New settings are deliberate; never carry the example's 1–1000 into a working INI.
        updated = ('; Настройки нумерации. Существующий реестр не заменяйте пустым.\n'
                   '[Numbering]\nPrefix={}\nStartNumber={}\nEndNumber={}\nRegistryFile={}\n').format(
                       prefix, start, end, filename).encode('utf-8')
    else:
        updated = _relocated_numbering_ini(raw, filename)
    if updated != raw:
        jobs.append(dict(path=ini, data=updated, expected=guard['sha256'] if guard else None,
                         create=raw is None, is_self=False, read_guards=dependencies))
    if guard and jobs and not any(job['path'] == ini for job in jobs):
        jobs[0].setdefault('read_guards', []).append(guard)
    for job in jobs:
        job['root_identity'] = folder_identity(folder)
    return jobs


def prepare_jobs(rows, fetcher=None):
    if not rows or any(not row.get('eligible') for row in rows):
        raise ValueError('Отметьте доступные скрипты')
    fetcher, jobs, seen, total = fetcher or download_bytes, [], set(), 0
    for row in rows:
        if row.get('operation') not in ('install', 'update'):
            raise ValueError('Неизвестное действие')
        if row.get('origin') == 'github':
            entry = row['remote']
            raw = _verified_download(entry, MAX_SCRIPT_SIZE, fetcher)
            info = internal_info(entry['file'], raw)
            declarations = version_declarations(source_text(raw, ntpath.splitext(entry['file'])[1]),
                                                ntpath.splitext(entry['file'])[1])
            if (info['label'] != catalog_version(entry) or info['meta'] is not None
                    or not any(k == 'SCRIPT_VERSION в шапке' for k, _ in declarations)
                    or not any(k.casefold() == 'script_version' for k, _ in declarations)):
                raise ValueError('Версия/шапка исходника не соответствует manifest: ' + entry['file'])
            payload = pack_script(raw, entry['file'])
        else:
            raw = read_script(row['new_path'])
            if digest(raw) != row['source_hash']:
                raise ValueError('Источник изменился. Выполните проверку заново')
            payload = pack_script(raw, row['new_path'])
        jobs.append(dict(path=row['path'], data=payload, expected=row.get('target_hash'),
                         create=row['operation'] == 'install', is_self=row.get('is_self', False),
                         root_identity=row.get('root_identity') if row['operation'] == 'install' else None))
        if (row.get('origin') == 'github' and row['remote']['id'] != 'NX_Number_Program_Folders'
                and row['operation'] == 'install'):
            config = row['remote'].get('config')
            config_existed = config is not None and os.path.lexists(_companion_target(config, row['path']))
            companions = [] if config is None or config_existed else [config]
            # Never rebuild a lost registry for an existing INI. Custom RegistryFile is user data.
            if config is not None and not config_existed:
                companions += row['remote'].get('install_files', [])
            for record in companions:
                target = _companion_target(record, row['path'])
                if os.path.lexists(target):
                    continue
                raw = _verified_download(record, MAX_CONFIG_SIZE if record['file'].endswith('.ini') else MAX_SCRIPT_SIZE, fetcher)
                if record['file'].endswith('.ini'):
                    config_parser(raw)
                jobs.append(dict(path=target, data=raw, expected=None, create=True, is_self=False,
                                 root_identity=row.get('root_identity')))
    for job in jobs:
        key = path_key(os.path.realpath(job['path']))
        if key in seen:
            raise ValueError('Файл выбран несколько раз: ' + job['path'])
        seen.add(key)
        total += len(job['data'])
        if total > MAX_BATCH_SIZE:
            raise ValueError('Общий объём выбранных файлов превышает 128 МБ')
    return jobs


def _reject_link(path):
    if os.path.lexists(path):
        info = os.lstat(path)
        if stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) & 0x400:
            raise ValueError('Ссылка или reparse point не обновляется: ' + path)
        if not stat.S_ISREG(info.st_mode):
            raise ValueError('Ожидался обычный файл: ' + path)


def open_replace_guard(path):
    """Guard preflight reads on Windows; close before replacing this file."""
    if os.name != 'nt':
        return open(path, 'rb')
    import msvcrt
    from ctypes import wintypes as W
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateFileW.argtypes = [W.LPCWSTR, W.DWORD, W.DWORD, ctypes.c_void_p, W.DWORD, W.DWORD, W.HANDLE]
    kernel.CreateFileW.restype = W.HANDLE
    kernel.CloseHandle.argtypes = [W.HANDLE]
    # FILE_SHARE_READ only: other readers are allowed during preflight,
    # but writers and renames must wait until this guard is closed.
    handle = kernel.CreateFileW(path, 0x80000000, 1, None, 3, 0x80, None)
    if handle == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        descriptor = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
    except Exception:
        kernel.CloseHandle(handle)
        raise
    return os.fdopen(descriptor, 'rb')


def _stage_bytes(path, data):
    stage = os.path.join(os.path.dirname(path), '.nxupdater-' + os.path.basename(path) + '.' + str(os.getpid()) + '.' + uuid.uuid4().hex + '.pending')
    try:
        with open(stage, 'x+b', buffering=0) as stream:
            write_checked(stream, data)
        if os.path.isfile(path):
            os.chmod(stage, stat.S_IMODE(os.stat(path).st_mode))
        return stage
    except Exception:
        if os.path.isfile(stage):
            os.unlink(stage)
        raise


def _install_staged(stage, target):
    if os.name == 'nt':
        os.rename(stage, target)  # Windows rename fails if target already exists.
    else:
        os.link(stage, target)  # Exclusive creation; stage cleanup belongs to the caller.


def commit_jobs(jobs, replace=None):
    """Preflight the entire selection; use same-directory stages and RAM rollback."""
    replace = replace or os.replace
    staged, committed, created_dirs = [], [], []
    guards = {}
    try:
        with ExitStack() as locks:
            read_sources = {}
            for job in jobs:
                for dependency in job.get('read_guards', []):
                    source = dependency['path']
                    if source in read_sources:
                        if read_sources[source] != dependency['sha256']:
                            raise ValueError('Файлы нумерации изменились во время подготовки: ' + source)
                        continue
                    _reject_link(source)
                    stream = locks.enter_context(open_replace_guard(source))
                    if digest(stream.read(MAX_SCRIPT_SIZE + 1)) != dependency['sha256']:
                        raise ValueError('Файлы нумерации изменились. Выполните проверку заново:\n' + source)
                    read_sources[source] = dependency['sha256']
            for job in jobs:
                path = os.path.abspath(job['path'])
                if path != job['path']:
                    raise ValueError('Нужен полный путь рабочего файла')
                parent = os.path.dirname(path)
                if not os.path.isdir(parent):
                    if not job.get('allow_directory') or path_key(parent) != path_key(os.path.abspath(NUMBERING_DATA_FOLDER)):
                        raise ValueError('Папка назначения отсутствует: ' + parent)
                    os.makedirs(parent, exist_ok=True)
                    created_dirs.append(parent)
                if job.get('root_identity') and folder_identity(parent) != job['root_identity']:
                    raise ValueError('Рабочая папка изменилась после проверки')
                job['parent_identity'] = folder_identity(parent)
                _reject_link(path)
                if job['create']:
                    if installation_conflict(path):
                        raise FileExistsError('Файл уже существует и не будет заменён: ' + path)
                    job['before'] = None
                else:
                    stream = locks.enter_context(open_replace_guard(path))
                    guards[path] = stream
                    before = stream.read(MAX_SCRIPT_SIZE + 4097)
                    if digest(before) != job['expected']:
                        raise ValueError('Рабочий файл изменился после проверки: ' + path)
                    job['before'] = before
            for job in jobs:
                job['stage'] = _stage_bytes(job['path'], job['data'])
                staged.append(job['stage'])
            try:
                for job in jobs:
                    path = job['path']
                    if folder_identity(os.path.dirname(path)) != job['parent_identity']:
                        raise ValueError('Папка назначения изменилась')
                    _reject_link(path)
                    if job['create']:
                        if installation_conflict(path):
                            raise FileExistsError('Имя уже занято: ' + path)
                        _install_staged(job['stage'], path)
                    else:
                        with open(path, 'rb') as source:
                            if digest(source.read(MAX_SCRIPT_SIZE + 4097)) != job['expected']:
                                raise ValueError('Рабочий файл изменился перед заменой: ' + path)
                        # Windows cannot replace the destination while our own
                        # guard is open. Release only this file immediately
                        # before the atomic rename; other jobs remain guarded.
                        guards.pop(path).close()
                        replace(job['stage'], path)
                    committed.append(job)
                    with open(path, 'rb') as check:
                        if check.read(len(job['data']) + 1) != job['data']:
                            raise OSError('Проверка установленного файла не пройдена: ' + path)
            except Exception as exc:
                errors = []
                for job in reversed(committed):
                    try:
                        _reject_link(job['path'])
                        with open(job['path'], 'rb') as current:
                            if digest(current.read(MAX_SCRIPT_SIZE + 4097)) != digest(job['data']):
                                raise ValueError('Файл изменён другим процессом; автоматический откат запрещён')
                        if job['before'] is None:
                            os.unlink(job['path'])
                        else:
                            rollback = _stage_bytes(job['path'], job['before'])
                            staged.append(rollback)
                            os.replace(rollback, job['path'])
                    except Exception as restore_error:
                        errors.append(job['path'] + ': ' + str(restore_error))
                if errors:
                    raise RuntimeError(str(exc) + '\nНе удалось завершить откат:\n' + '\n'.join(errors)) from exc
                raise RuntimeError('Запись отменена; прежние файлы восстановлены.\n' + str(exc)) from exc
    finally:
        for path in staged:
            if os.path.isfile(path):
                os.unlink(path)
        for directory in reversed(created_dirs):
            try:
                os.rmdir(directory)
            except OSError:
                pass
    return len(jobs)


def apply_updates(rows, fetcher=None, replace=None, defer_self=False):
    jobs = prepare_jobs(rows, fetcher)
    pending = [job for job in jobs if job['is_self']]
    if len(pending) > 1:
        raise ValueError('Самообновление выбрано несколько раз')
    if pending and not defer_self:
        raise ValueError('Самообновление выполняется только после закрытия окна')
    regular = [job for job in jobs if not job['is_self']]
    commit_jobs(regular, replace)
    # Code is already committed. Missing/locked/conflicting data or failed
    # migration may postpone setup, but must never roll back a script update.
    for row in rows:
        if row.get('origin') == 'github' and row['remote']['id'] == 'NX_Number_Program_Folders':
            row.pop('numbering_notice', None)
            try:
                commit_jobs(_numbering_jobs(row, fetcher or download_bytes))
                if _numbering_files_missing(row['remote'], row['path']):
                    raise ValueError('Проверьте INI нумерации и путь к Excel-реестру.')
            except Exception as exc:
                row['numbering_notice'] = str(exc)
    return pending[0] if pending else None


def choose_registry(parent):
    from ctypes import wintypes as W
    dlg=ctypes.WinDLL('comdlg32',use_last_error=True)
    class OPENFILENAME(ctypes.Structure):
        _fields_ = [('lStructSize', W.DWORD), ('hwndOwner', W.HWND), ('hInstance', W.HINSTANCE),
                    ('lpstrFilter', W.LPCWSTR), ('lpstrCustomFilter', W.LPWSTR), ('nMaxCustFilter', W.DWORD),
                    ('nFilterIndex', W.DWORD), ('lpstrFile', W.LPWSTR), ('nMaxFile', W.DWORD),
                    ('lpstrFileTitle', W.LPWSTR), ('nMaxFileTitle', W.DWORD), ('lpstrInitialDir', W.LPCWSTR),
                    ('lpstrTitle', W.LPCWSTR), ('Flags', W.DWORD), ('nFileOffset', W.WORD),
                    ('nFileExtension', W.WORD), ('lpstrDefExt', W.LPCWSTR), ('lCustData', ctypes.c_ssize_t),
                    ('lpfnHook', ctypes.c_void_p), ('lpTemplateName', W.LPCWSTR), ('pvReserved', ctypes.c_void_p),
                    ('dwReserved', W.DWORD), ('FlagsEx', W.DWORD)]


    dlg.GetOpenFileNameW.argtypes=(ctypes.POINTER(OPENFILENAME),);dlg.GetOpenFileNameW.restype=W.BOOL
    dlg.CommDlgExtendedError.argtypes=();dlg.CommDlgExtendedError.restype=W.DWORD
    buf=ctypes.create_unicode_buffer(32768);ofn=OPENFILENAME();ofn.lStructSize=ctypes.sizeof(ofn);ofn.hwndOwner=parent
    filters=ctypes.create_unicode_buffer('Excel (*.xlsx)\0*.xlsx\0\0')
    ofn.lpstrFilter=ctypes.cast(filters,W.LPCWSTR);ofn.lpstrFile=ctypes.cast(buf,W.LPWSTR);ofn.nMaxFile=len(buf)
    ofn.lpstrTitle=window_title('Выберите существующий реестр .xlsx');ofn.Flags=0x80000|0x1000|0x800|8
    if dlg.GetOpenFileNameW(ctypes.byref(ofn)):return buf.value
    code=dlg.CommDlgExtendedError()
    if code:raise OSError('Не удалось открыть выбор реестра: 0x{:X}'.format(code))
    return ''


def configured_source(settings):
    return settings['manifest_url'] if settings.get('source_type', 'github') == 'github' else settings['update_folder']


@contextmanager
def single_instance():
    if os.name != 'nt':
        yield
        return
    from ctypes import wintypes as W
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateMutexW.argtypes = [ctypes.c_void_p, W.BOOL, W.LPCWSTR]
    kernel.CreateMutexW.restype = W.HANDLE
    kernel.WaitForSingleObject.argtypes = [W.HANDLE, W.DWORD]
    kernel.WaitForSingleObject.restype = W.DWORD
    kernel.ReleaseMutex.argtypes = [W.HANDLE]
    kernel.CloseHandle.argtypes = [W.HANDLE]
    handle = kernel.CreateMutexW(None, False, 'Local\\NXOpenScriptsUpdater_V1')
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    owned = False
    try:
        result = kernel.WaitForSingleObject(handle, 0)
        if result not in (0, 0x80):
            raise RuntimeError('Апдейтер уже открыт в этом сеансе Windows. Закройте другое окно.')
        owned = True
        yield
    finally:
        if owned:
            kernel.ReleaseMutex(handle)
        kernel.CloseHandle(handle)


def _process_running(pid):
    if pid <= 0 or pid == os.getpid():
        return True
    if os.name != 'nt':
        try:
            os.kill(pid, 0)
            return True
        except ProcessLookupError:
            return False
        except PermissionError:
            return True
    from ctypes import wintypes as W
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenProcess.argtypes = [W.DWORD, W.BOOL, W.DWORD]
    kernel.OpenProcess.restype = W.HANDLE
    kernel.WaitForSingleObject.argtypes = [W.HANDLE, W.DWORD]
    kernel.WaitForSingleObject.restype = W.DWORD
    kernel.CloseHandle.argtypes = [W.HANDLE]
    handle = kernel.OpenProcess(0x100000, False, pid)
    if not handle:
        return ctypes.get_last_error() != 87  # Access denied is not proof of exit.
    try:
        return kernel.WaitForSingleObject(handle, 0) != 0
    finally:
        kernel.CloseHandle(handle)


def cleanup_stages(settings):
    # Delete only our strict filenames from processes that no longer exist.
    folders = {os.path.abspath(settings['working_folder']), os.path.abspath(NUMBERING_DATA_FOLDER),
               os.path.dirname(os.path.abspath(settings['config_path']))}
    if settings['working_recursive'] and os.path.isdir(settings['working_folder']):
        folders.update(os.path.dirname(path) for path in iter_scripts(
            settings['working_folder'], True, threading.Event(), include_empty=True))
    pattern = re.compile(r'^\.nxupdater-(.+)\.([1-9][0-9]*)\.([0-9a-f]{32})\.pending$')
    for folder in folders:
        if not os.path.isdir(folder):
            continue
        with os.scandir(folder) as entries:
            for entry in entries:
                match = pattern.fullmatch(entry.name)
                if (not match or entry.is_symlink() or not entry.is_file(follow_symlinks=False)
                        or ntpath.splitext(match[1])[1].lower() not in SCRIPT_EXTENSIONS | {'.ini', '.xlsx'}):
                    continue
                validate_leaf(match[1])
                if not _process_running(int(match[2])):
                    os.unlink(entry.path)


def _public_date(value):
    import datetime
    if isinstance(value, str) and re.fullmatch(r'[0-9]{4}-[0-9]{2}-[0-9]{2}', value):
        try:
            return datetime.date.fromisoformat(value).isoformat()
        except ValueError:
            pass
    return ''


def live_scan(settings, cancelled, fetcher=None, self_path=None):
    """Only catalog identities may enter either source mode. Never fall back to a directory listing."""
    fetch = fetcher or download_bytes
    if settings['source_type'] == 'github':
        return scan_github(settings, cancelled, fetch, self_path)
    manifest = validate_manifest(fetch(validate_raw_url(settings['manifest_url'], manifest=True), MAX_MANIFEST_SIZE, cancelled))
    allowed = {script_identity(e['file'])[0]: e for e in manifest['scripts']}
    buttons = [b for b in configured_buttons(settings, cancelled) if b['identity'][0] in allowed]
    rows = scan(buttons, settings['update_folder'], settings['update_recursive'], cancelled,
                settings['working_folder'], settings['exclude_files'], allowed)
    minimum = parse_version(manifest['min_updater_version'])[0]
    for row in rows:
        row['catalog'] = allowed[row['identity'][0]]
        if minimum > parse_version(SCRIPT_VERSION)[0]:
            row.update(eligible=False, checked=False, status='Сначала обновите апдейтер из GitHub.')
    return rows


def browser_row(row, index):
    entry = row.get('remote') or row['catalog']
    exists = row['operation'] != 'install'
    v = row.get('identity', (None, None, ''))[1]
    installed = row.get('installed_label', '').rstrip(' *') if v is not None else None
    available = row.get('available_label') or '—'
    action = row['operation'] if row.get('eligible') else ''
    status = row.get('status', '')
    self_target = bool(row.get('is_self'))
    default = bool(action=='update' and row.get('checked') and entry['id'].casefold()!=UPDATER_ID)
    if action=='install': kind='install'
    elif action=='update': kind='update' if (row.get('checked') or status.split(';')[0]=='Новая версия' and self_target) else 'manual'
    elif status=='Установлена эта версия': kind='current'
    elif status.startswith('На ПК более новая'): kind='ahead'
    else: kind='blocked'
    release = _public_date(entry.get('release_date')) if available == catalog_version(entry) else ''
    return dict(id=entry['id'], name=entry['name'], file=ntpath.basename(row['path']), target=row['path'],
                source=row.get('new_path') or '', installed=installed, available=available, exists=exists,
                kind=kind, operation=action, checked=default, self=self_target,
                reason=status if kind in ('manual','blocked') else '', description=entry['description'],
                release_date=release, i=index)


class CatalogSession:
    def __init__(self, path, cancelled, fetcher=None):
        self.path, self.cancelled, self.fetch = path, cancelled, fetcher
        self.rows, self.settings, self.epoch = {}, None, 0

    def fresh(self, cfg=None):
        if cfg is None:
            cfg = load_settings(self.path)
        check_working_folder(cfg['working_folder'])
        raw = live_scan(cfg, self.cancelled, self.fetch, self.path)
        check_cancelled(self.cancelled)
        return cfg, {(r.get('remote') or r['catalog'])['id']: r for r in raw}

    def refresh(self, startup=False):
        self.rows, self.settings = {}, None
        self.settings = load_settings(self.path, allow_unset_folder=True)
        if startup and self.settings['working_folder']:
            try:cleanup_stages(self.settings)
            except (ValueError,OSError):pass
        check_cancelled(self.cancelled)
        _, self.rows = self.fresh(self.settings)
        self.epoch += 1
        return dict(type='state',phase='ready',epoch=self.epoch, folder=self.settings['source_type']=='folder',
                    workingFolder=self.settings['working_folder'],
                    rows=[browser_row(r,i) for i,r in enumerate(self.rows.values())])

    def change_folder(self, folder):
        # Only paths from the native picker reach here; HTML sends no path.
        if not os.path.isabs(folder) or path_key(resolve_setting_path(folder, os.path.dirname(self.path))) != path_key(folder):
            raise ValueError('Выберите папку с полным путём без переменных окружения.')
        folder = os.path.normpath(folder)
        check_working_folder(folder, require_write=True)
        cfg = load_settings(self.path, allow_unset_folder=True)
        if self.settings is not None and self.settings != cfg:
            raise ValueError('INI изменился. Повторите проверку перед выбором папки.')
        if path_key(cfg['working_folder']) == path_key(folder):
            return False
        self.settings = save_settings(dict(cfg, working_folder=folder), folder_only=True)
        self.rows = {}
        self.epoch += 1
        return True

    @staticmethod
    def ticket(row):
        # The confirmation binds source, path and both file revisions, including companion hashes.
        return (row['path'], row['operation'], row.get('new_path'), row.get('source_hash'), row.get('target_hash'),
                row.get('root_identity'), row.get('is_self'), row.get('eligible'), row.get('status'),
                row.get('remote') or row.get('catalog'))

    def apply(self, epoch, ids):
        if (type(epoch) is not int or epoch!=self.epoch or not isinstance(ids,list) or
                not 1<=len(ids)<=200 or any(not isinstance(k,str) or k not in self.rows for k in ids) or
                len(set(ids))!=len(ids) or any(not self.rows[k].get('eligible') for k in ids)):
            raise ValueError('Выбор устарел или недоступен. Повторите проверку.')
        cfg, fresh = self.fresh()
        if cfg!=self.settings or any(k not in fresh or self.ticket(fresh[k])!=self.ticket(self.rows[k]) for k in ids):
            raise ValueError('После подтверждения изменился каталог, рабочий файл или INI. Повторите проверку и выберите скрипты заново.')
        rows = [fresh[k] for k in ids]
        pending = apply_updates(rows,self.fetch,defer_self=True)
        return pending, rows


def web_document():
    import base64, html, zlib
    return (zlib.decompress(base64.b64decode(_PAGE)).decode('utf-8')
            .replace('__VERSION__',html.escape(SCRIPT_VERSION,quote=True))
            .replace('__AUTHOR__',html.escape(SCRIPT_AUTHOR,quote=True))).encode('utf-8')


# Unmodified Microsoft WebView2Loader.dll x64, package 1.0.2903.40.
# Copyright (C) Microsoft Corporation. All rights reserved.
#
# Redistribution and use in source and binary forms, with or without
# modification, are permitted provided that the following conditions are
# met:
#
#    * Redistributions of source code must retain the above copyright
# notice, this list of conditions and the following disclaimer.
#    * Redistributions in binary form must reproduce the above
# copyright notice, this list of conditions and the following disclaimer
# in the documentation and/or other materials provided with the
# distribution.
#    * The name of Microsoft Corporation, or the names of its contributors
# may not be used to endorse or promote products derived from this
# software without specific prior written permission.
#
# THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
# "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
# LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
# A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
# OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
# SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
# LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
# DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
# THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
# (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
# OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
# BEGIN GENERATED WEBVIEW RESOURCES
_PAGE = (
    b"eNqkulmy61iWJfZ/R3HLP1SZxecBgiS6yIwyoQeIlugI4CcNPUD0fSN9lDQGfWsOklmZySSTNIWoKWgkOrzvuYe7R1aZGtq7RuIAZ+99drP22rD3"
    b"z/8mbqNp75LPfKqrf//xz//m558/VffT7uJgSj7NaCi6afz8bz8FS5E/i2ZKhjSIks+ffwbPvrd8VkGT/eWnYf7pE+wIfg6iKGmmv/zUJO0vK133"
    b"85IMY9E2f/npX/7FYQ1T1NR/+Zff3A7mKW+H913StgTNADff4pMgBl91MgWfUR4MYwLkzlP6M/7TL8tNUCd/+WkpkrVrh+mnz6gFFr7Vr0U85X+J"
    b"k6WIkp+/Lr4VTTEVQfXzGAVV8hf42y+7fk6L6S9RC0z8VWw+Td3PST8Xy19+or+L/NlMonkopv1nva2KaP+NrjhJg7mafh6H6PPfNm2T/Nt/+hy/"
    b"HPd9acyDC4L+PEHcwNd46OZ0kryeUVwRxislKC/NW+FFXG4LUQUmKaeI8pe3hGmvku8C5mYM0uTnoqmKL+FFnX3dePvvz//0mQJDfnsNDGuS6Pf2"
    b"tOHrj0thMCY/gyP9upC2Qw3iN4FA/Vj7g5+jtmoH4L88qZPfnL9tqv2zKrJ8ej8/FVOV/Pu//o9//Z/++r//9f/46//81//tr/8R/Ppf/vofP//T"
    b"f/fX//U//Qfw8//8T//9+9Y70f6v//A/fP4mKX5c/5IG/wx9F/fxz1/u+PfQv/ug224f3so+L2cY/bTy5FN8p+WnPrTvM36SX8k0fv7DO4rjnyEo"
    b"K6Z8Dv8UtTU0jPUIfWXxP358WHkxfnLgFJ9mm05rMCSfYAEEN2nGJP6cmxhInYB8U5Q/tS5pvj8sf3/g26fzPak/4T/Bf/ou7Mfet5io7QogJEyq"
    b"dv32GTTxezGoxvYzWIKiCsIq+VyBYZ/BJ0c+PoPpzx+/2NsCVe+Y/pD2p3bIPj4+fv7//vn4OoDOqp+cplqfskizqsn+1v7Pnz8v6CeXhMMcDDvw"
    b"7Bn7/6XwQzdYUqFk9uMdn6wFB/9s0y9n/p0jP/9B4+R//Hy7f2pB2hf1XL2xZ22HKgalm3yAMgZu7GqQbW8pIA2B/9ohmIol+cr+z+577MdvXyLm"
    b"7l3XX9q+7kZDEryz+iNJQY5PX6YEURAndRF9hQbUVTYXQHUEhNf1/EaKZPweNiAQSF+AHSBU6ZAk79WPd4zAFSgLYGYJgPFzzYso/9I3ftbBDiL/"
    b"CQp/ADnwFfz6LQRcgCe7YJga4Pu86D6+UqAFlg7jnz6+nAWcAfIEZM34dYBf0/G7ZGANEDyDhW/AVXNcvH/UbVykxXdNH0AjOMlQhPP03gUMBtUZ"
    b"gNxsm+z9DYTuX85u2ulzbCuQo/t7sR6TaknGP70r6uNL2TdgbFQBHe+Nzf4JyqFYvjv9fWhwPwqatzkhKJXqbUhSh0kcg19/sALYBbXDd23fkx6I"
    b"G38puh/uBa7Og+nr1pCMyQC89fHGnfFXa9/Hflv7R0O+bP7hoLez/3Z//PaRtytIn+HL2LcQYO+QVEnwtxJ/a/wKwedXIwTJ8UvlfflieDeCIfnK"
    b"PpA+fwsEWAtAOH/Bid/Uf9wCq9/KQHOr9g/w7Jf/2mj+kvKVj2/149u106+2t19wUwy/PQDICoblRFW0AD6aHz/9Dq9+AjakIHXe1rzFgA75Nj8t"
    b"KqD/11N+j+/nr8D5IYA4JMM/jP/4r9n+dmAEdg4gbepgKN/hG0FNRfnbHcVXcn98TwygsJ0HwAa+FH4DeVCAAI8/OMNXJH4c+av8wFF+Mn5E9jsC"
    b"qEH9uzO8vfQ95GOXRD9y+rvyzyCdvsPxR/RrBxiB4K/AgLO8pWtguWiC6hdo+6N/3siRfG9wwE2/h35Q+B3oeV85NH78Nnv/6L/PX/331qn8Unz/"
    b"is4/VE0NIOctLYi/ampqv4G7VTKBi28f7/qYQ4BB0/xeAAzrF6x458UXwLTVm3h9z9f0x4F+Nfr7yscfXfDtrRCwpyZ7C323+OB7poHlN0r+koG/"
    b"d8bb9o8mWT+TZimGtnn7+H3Y77317484FlnzrrHkrSZ5/wJFnQF4rN+/pyTKmwLQro8VMCgQRaD+e8F1QEr7dbQvOvGLx3+E63c2AfU6ayii+SYK"
    b"n//VJ62pzI+i0JOhLsavXgbyE8hNwOGAdtDnASh9Yfa7bQA0zpJvvxj9Q3UbTqCIgRc+gnfP/tWzv9P9tWl+9/w35u7fvp4EuJt8CfxCvR8ovP8e"
    b"+r63EICs1e9AGtTdr5dfRGH8rdqPv6kFGfHFaX44JG3fjeEdMuCtuHgn8vjnjw/4Hz/VpPiOYH8XyqYdfsmYAkS+APsA2s4gQ/6WPN9AQX/+mjlg"
    b"wx+TGhT3Lz3tR8cAspIqBUG5/ON/eee/6tBfpP3SOf7f9Itvf2gYSQDQ4R2Qj3cKgWB+b5yAISzJ59+wAsAxQLjvLf03ePeF8QD2vreyX4At/vzh"
    b"zzf6TGDPzwHon6Aukm36Be3yuQ6anwGUx19k7j2tvGuiHd7O/LKgA4Z2Q/EmMzUwElTG3x5/0+o3XwfSkioev4753vdWAESEwJ+AiH1H8t9173ZM"
    b"ftnzo/0ClC8AWL/nmb+hFcjWAUTnClKj/bug/OdjArZ93fkdTn+8cfp7uwDmjJ/J1gHvFdPnu5zBDPCupd8U4I/K+8WSqB1AP+/eCQuq7I8o+qOp"
    b"gCdA9H9A83ueeHfOd138yHzgxvrLIW+L3y3iDdLdmyc0vwGM96HfHfP2j1+MoPlh9o/T/isA/qPl/pgZfvPs7+rwTeRABf9gD18s5DsrrNt3iSdN"
    b"DOaN5C0riAHVmIqvNrp//NHt4NEtSrqvcg6ismlXkPtZ8sNLP+APPPc3Oz7+NZu/p/DvjB6+l8l39vDH8Hz8LTzAN8h33/wB336FIyDqb+D07V9r"
    b"Qd8+6nn88sRvSxbEAZAkELi/pxTfQfBr03cX/q67/pGD/bYuP/9z3Ovj/yn3+vzPcK+Pv3GvP3YZ691lVPLdWn4/1YUJQMy38Bkkw/tIS1sAQp/+"
    b"tiH/gjq/oPObu368rQH1/qZyoknLpKiwxoclsN/HMVPjrCdpsJ+i+akbmiMyLPP5E2mC65++fT5FMAnb1id4wiBVywPzwSepep+SqDLfPlgXDFqm"
    b"+akZn6KiyyLLfPsUVVq2GVHlPymwT9XeA58iWkCopX1t/SFKZME+7gPYQgvgkqREWbS8b5+caKlvmRwQSn7qpGGJtC2TxqduG7oG5kZSZYBYVVQ5"
    b"A2hhFVa1PoBVtKZ7hsgL1jewyQKL3z4tg2RYhTSkb28LNXBk4/PrkT8BK4GMT9Zh3x4QSFn+BHc/fpXxKWgyA56mWGA9CQbJ7+YA67/89+2TIRWS"
    b"Z82/yX0/9v0EH3/zwHsDz6qsQcrfPk2dpcX3D+A60WBp68tXwN3g8PKXhYBTmOzDBgvguY8fKkAMBPZLBbCZBP/od2p8fp1YBSd8y7E0w/rVlKdo"
    b"st8+SUM0gQkfnKEBc98hBDveQbeBC9/xUn/Y+w7Le+3vEwI89d798f2ADEvKQKD5NuPvnv3Tx7+DPv7rrzdB7/dz/82PXzVoDH/+yaS+vyL56Z++"
    b"vyp6v0r5c/OmgtX3lTV5Q8yf4fP5kzifv6+BGu2qYP/zuAbdP41D9Od5qP7hp69XTO/70Nqm6eWf3i+R0Nu3+EzwSkZS5Psj7yRJ2e9f1I1+X68c"
    b"SbLkf+nDt37C36TdoA4nYgjRKTmzuJSQ5fiUXd14jyEsh+XszL4194zm1IIY2UcmZeFEZgFr07dMIxmabpgbpWZiSSKkR9Eklxc3oX08FAqejsPn"
    b"6IVadGy+MiHfPbp4fGRK342wjA1XklGvSRnJnRlfnRezxMZWmatrXW5CwhTLoDuYDr0/ulX4rxePHmE+k5kYOM8UglqOR+tzKnV+APMTq1xzISmM"
    b"grc0gVHZ6QnPXV4TG4N76RjhN2QztaoSUcU/hxkVoJr7CEdeLx+SVz165uoSnuMswkVqJgr17uviK27ZnWhkHwJtsAf+Vun+KPHijhHiebnaB+VP"
    b"hKmgex/d5V1Kn23W8bSl5JwwbdsDuyWnwk3rquzvhRomkn+T5Cildj5suGI6denQ3NqynaEKPub9YEJ2asXaNF1Gzsx0UIOSLcyXWu6z6or562JM"
    b"GS64XHCHBaWOZt45mQlO2/QKhf1VJXvlgeGsXeZ16VCqWooJigacd7mxHMJtd6levFxO/PmEw5iUCAyAI0eLTd9iz/V2RlZ+vxbiSNrpOSUuVU8o"
    b"BLQs0AKlIa4F+O701rmZxUtj8dWeMO28FOpIFI1BmWbPpNhLvEvzuXHRgSDu6GuD4Etk2vEY3TtI2vjrw8IMDyJMdtWoMHugbeJhz4MIHguEM66T"
    b"XhDgw0NxQjjT992BnAp7GBPqta+xv/RJ7b12RH5SBvtg6DnLb5lY5Psssex66weZzXahpmjjfqtRueTsi6g4mi+JhVh4GvtIlC3fnhaVm9KrTfzC"
    b"kAVZYkRiJgqcemRZ7j0eIstKnr09ONtlnkwPBcF8DtRjmKf6ssQY7uBRmCzhldDD+emfInxDd6nQyeUSCZDpise4QijH9cgdpuihNMa8pubGzPi1"
    b"ou7kxrIdL5Mdt9r9haF4WuVf6uplN5gKcaMtnyyV1UZH7h0PrfgL3zVhOxqsQj2euWerbeGN9NwabwFE4RxLUkmFZnm1HOllcX1VKF2W6a9m1gfl"
    b"QJ4Wc0NDokXdIjpwQyKmecamZWhXqwrQk+NdirIg8ztFCw82f5xS9opCUHln6YfdQVpYxdHcLIuCKEtJSIOLQxxcG2zgsfQa3Y3Q8Zy6emymUiRz"
    b"SMzPLasL3BCrLlcs5EpyGNpIY+GfdZ1IlxNyqg5UlRTLc8SNK3PPy8u5ge5bVtKD/cSFjBRSf0FWEPMoaS8iu3JP1te5lOJSs9MaF+qb9uVuSxpq"
    b"zYiNttJN2v1OP8a9LfRTsmiAYzSys0D9Ep36K/3qbC0itZHU27OkMBp/LnsEJ7XqpVYTp/HUNYOf5ZUgH6fNxDUcSi9TeJY4jcokTfFl2L6taqJ4"
    b"2zYuBAs9+ejumzzYyVJYatFLM4ejcxa0a1KZznQ5QwfXUPI9MbeL6RmMJm58r9u4kd31mcORk1AvNNlWLfk8912jwn7bO3sSUDh6t9YgIxbtcrJv"
    b"Fq718Q0xaFyHrYwhjc1F7nlKZrCCNrhBQ87S9Ocr7cFUjYwXNuaez6JHb82DlYPQzaEnysrewJwlXoXiHdebGRLS7iKb0Ml/04vK9u4G3Z2gUasf"
    b"hCRiF8z2cykIHBWDEixhOqg5xaflijWsBd3rqjlFuXy+RjCbBj4VjYdPixHUJ5Jh9m7edvJo+PzWOHTmaXEpvywStjHkjpk5P/Q4QrL2kz7fctWQ"
    b"7ne5Ll3LY9m2fuDD6Twz7cAOcn9Fpr5KMRey2ctziEbybnWEfZlOcCYH9lnpA8e/wdspeigPqiSZ+31+PB+k7SO9HcAMMz9OYkMKdz84B6UkiJHv"
    b"oT7hefjKSbEJS5e6N5SeedpOP9hN+IwUNMBo9FCHHkXpG/i+jePL2/X2tReo/krSo+oIw902GCH4vRHNcT2LtCKw3WW76CuBhrDtU4ZZVKs9mpPC"
    b"e5OJ1myGMxBEEEPdpNfTPJcOopHU65UN8Q5850J835MtzlEYGbz0hYGww3zNTbdbw01AHqtkhb59TNfLrvsi6jvIlPskN7GPmWRyKCVgeFr6Y9A0"
    b"jHenRoB4MSUbmeoYmveurqkRd/xqnRFnPKbhCbA9v2DakZPcgCkXY0lHKtHFYVMbZBVeaEQ6dnfuDGQBgDy0GlFfA21pIBjDnMa19dJGRG9C2oZE"
    b"jhjLh0JYzhokp3U2EjaAh/wKi15FPMyUWeNJnfNzBe0PnZbHni6xgBwzZvW2gsdTauvCbiEHk7xusiHN11PzggTTmnOv9rpqsBNYlGA/s0fcOl3n"
    b"IdVFK6RCNu+eigGvhqfKdp/JfYCdqxVfi+ZEblrJR7e8YkmTo2ThdCOOIJ5PfkdrzHF/SHSMo3sA6bTtopqdpbdVekpFjBJbKQb3LsEpovd6ly6W"
    b"+1Gf59A62XBr0Egggc50qzL3dK3Oqc74WUoj+n4vHZo2ZGmZI8xO70g0zBaWM4rniasB+saLzDtcu5zT9bJmWm2mt3Dur0+6gINRvk4A2uXWc/nA"
    b"Kg17n0h5xlN4wqaqUrn8eroh/il5ilOZ2aVJdyxbRgTKBwnOMjsTC8TaPGyLTYu7UN4lFLlGVQ09vBqtmeMqQ8k28qjIl3N4XPYDCTOkeY3NIQh5"
    b"hOwvWnusxeXC8XTO0doMEwOoJzieutlT3ZR0eFKAIPFYbLcYOB06lvMDZ66s5md8kYeqY73o1FIk9KWKuiWz4pqR3sZzNUkDYlkbJJhRZonmx/FZ"
    b"MXF0YXZbES/SyOzoyEr8SMv1SKm4F0TsugMci917zjd+O7dZ7rob+LaMkmU1al813NB2/KClwla86Jzz7EmkZo3N1JGB10i7t6xIgabCqc/liQdQ"
    b"9TTwqGvWOaicK8ycsourh4j3PBQuY7H1kVK2UpDkdJT4gzlhjczQ5LUabq8Ce5z7hjAcPd0qXeoU/HJGOlmVnPlwqaa4d1bVZ7Afp74NBYr+jBaN"
    b"02bKjXfmdLN1sr9eZzM+VSEx4cVgZ7nIDdmKM+TKRA9Gch8OiW4FiQGOeV1j8BdcC+FU6C29X+GiQHP2sR6ldzK0c6eKQ6cqqf9I7g4dVyw7naET"
    b"ZrrLWR0vinejuyypo4F/3SUML7CF37al1jQmCLxnGNT6/dHcp0ycoGGMHAxPaP2swPzr4cVM7+diZZ2f5pbwJdQ9HxZvyD1y6gYj9jFWuraoAAl3"
    b"HU8Wmg5osaJprycVA5ct25068ZZFnalJW6EenNgXitG6HoxHxTuyPaJ6ZbWxgBicL696R+++LE6N49YXk5zMhj5xiDUxhvuwbXzbopzrsnuulIhu"
    b"gi6AB/JFsI8datwKbOjd7e73A807O1qnXOE4hsk7jjLvPtEI6yuwZOf1fKQ5lEtoti3O1bFJ179LdtU9r4vSGdxjbXjMQTP8mufyKhZtJBZ1gEgU"
    b"brF9Q0VGcVdpXDw4K1boC/bsUzsZkXJ6NfFSF6Nd1xPj7JQj27zBYA7nAbSyBdLKpqpFIXiablp1nS8n6hgxfBFGjIJsyQgypjx5dEkx3OM+5Zoe"
    b"eZGQjrarCK4RypDsOxmk3ScISwAeKtY9dpXBpudAdvIU0lwHOxVDc0dNOmT9bCHzq6SNnozeLmL8Kt172d6kF2CQXadBRCeeA5kDTUS9Mo+tDj1t"
    b"eJEWhBGqFiTUM8Xx+yVeq2JiqwwfziztvhKxXy2ptJk1kDPYbAVolhYPumYP+P6CpDatycV1Qxk+4Q3dIAnywolLMepZycS4X6rIjKR17StpkPP9"
    b"PEVuE+yeirrViqnqDXXtpcrB3FI6YE5cUffYx0LDUwGOZpWeTf/pLITvWOapPJXOgZjYgMCMeQMt9zzvl7FL3Bsj50VzZm+lc9dk/w0Kvn1DwpuZ"
    b"5l4Lo44fNQI7tx61giHHhmTMKmNuM/oruTfPSh2Me/9gvJveHhl5m1/kaawurDYOvMqHoRDgx8RONn991jN33uGWAPOB9jSFIAC00KuKYaHrh5iU"
    b"59MR99V8tETLgD4KjBEP3/KHaSalsjiz+/m+92hPo0/EzKVXPslrOh6VAc/XvbbFXPL27LX5/eP2UvhCvNBqlJGiOo2WA5ggFNgeLu0MXPrF3Xuo"
    b"o/8sxVbFioyyPV4jABwSw6Mkrr4awL3pjWhfljE8ok8fHSX2AkVXafXB/JCxuHErcfJ8btHTiWUulRyncrziFd4aZw4Mrc/z8EDvCjM16hDX6ovo"
    b"mRePFCDLIozDRmoQH2GumbDCTe4FyS5QUHMtxe3JvIgvXw+nPoGV6yVsDCslAAMUg029lXfE0sCw5A1FNknrSYADwBWWpkzOPAAlX8XrvX1MToBs"
    b"CiKcvKs5XiarmY32CQvVrPbC5koexU43SVgooyaRITgnDj50d0ya4eMGxZsOPRn8pgAinscFCvKqcKoHbNbKTQ0Zq4O8EwA25nnUrj+GHao020IV"
    b"xebfG5wEwyK0K+qlf1KvKDEvHdOeyqE63xcPC9wFFuVrc+iYLUY6dYY67hpTEpQEMjQRXFadlLu2yQ7OFTHgtCEyZqAXXrTpMlq8fUni15WV2tW/"
    b"QLS7pIOtYpaLoHf05Dp7qCvXZHCho4wP8XATG+XCdFhPM1Rn0ZL3aKknziu1TMgeRxXQ5Xaf7syhTTR7Dh7zfH8epxsD20PxMhQINVbYlfAqaCG8"
    b"MaVKMoOEziwKPUsSAl2e0Lmb1bA3XYya984etq46n3FXMNQUQK7dvuaH3iiWxtdK0MECBeEXFSEY3lbHhrniwd5MuG3YMfKqPcKyeUnAewxMHceB"
    b"EtPELVPMhsPRpVmEiOYBsL6LMIM2rMtOmJ0C+tRg3JZQGEt23mqLDQh9OlmlVGHpxTmfcN+dL5AH3H+cL1NPtGB7Q8wdZ8Y6r53JqTmxawXf8ZNf"
    b"Pk3cwCJCE7AIzG1TpC3t2aEbW4tPjkwNzs52ontCuhzXggO+qJ5dRs9AOu/V2vnm+awe3X3qcG86J41fsJDnY4nJz4CqtPWgxcORnG3YUW01NNkM"
    b"HRsYXyfj4PFHz3ZTrqokDC04v1F9fjdRNWRLDd1nlEDPMBHjvHWvdGeTpxRD0qOEaCw7TVf3uV62Fkfxo9CO6kxodyahOuHuPiqnEHC2eUCy02pY"
    b"JK+2r5ZXByrKy3Zv2z2h9/t+vIZwiyaY3t2Jn0I5BWNNILTEPeF7A8G3U6Lme1KEl56TOLiSxXIEWZHUrIgMPlHd73xyvvF2cOavN9SXhSeXyjIo"
    b"zisNQ4Xp0hmlMuuz4wjj4dcSXMLtEM/GK8Y9B8z8oVfNM3rF0ISTn8B9eFzZjYUAVobOZs9iyKXXQpkj+96c74DkpUMJ2eu5Dpv8dHMbffMtLTuu"
    b"EHeD8tKJEXHZsIwtnGDaLqkjL97tsbxSEpGvmpvK18qKwrIQJifaoT6Hxix2E1ScKxIRPO/gL/Ay6rR6QlSKPap785TVkBhDKaSbVFsZAo60wTMq"
    b"pg97g16RonxA6emMpjdMOC7eOYX68xCbRBLTZ/0hxjHthYri6JPcPo6UQMch9DpC1kYsuD7cB0GCSR6OAR3XnyzWyTSJQ2d0SePXiiTGkt8HA+9J"
    b"s6HubnCfb/GVSXk5rkmGwQqEPNLMK9GEGR053JmghCETZx1x96+SrswJoUjNsQ3b67pWDsMtSaz4qRYjjfrYEdsW0k10fP/Z2EhRzc/XTRmf6d00"
    b"aAKNZ+x6GalKCvvuKMvXw+xuBhSXMzeB+b0AI3Szs3t16tzLzG1j5ps12kZRWQX48EpwLhc7CbTCy8hop9HdJYqQWtc+F5g4YBzs+OvcPPtjv40U"
    b"mtIvU3nogFDnyNKt0w7PnpW3pNsn9Jm/qWJlOGB6v7twHCLn3dnvkXsjC04iXIdI8maDYEGEHGVczLsIbV56QfOmKV17zv0mL3qHHOTI6YurkmtX"
    b"XVn1ZIV59XHFw2qoAbhibGUbF+5K6rOf7gWHNgU7sgGlLPJAARJyVFZpBpC5DJQuuiCX+DvfXFr1ertDAWlvd0joz3xEzBzIwOXOFg0gi7p3uTkK"
    b"wbkaCk/xvdiNYD2sdLuRiHVnLumrLYTSflLpLAC0z7sbebbMYRUJiseKWrr48SPX06eqkcLt7uUgV9i+jNM8kLxw3ZneYdnzccqGlCJpliQK7/0G"
    b"VsxlBdnq2V4d/PkyLT/qLdHeYfWVcrTkJzfT166vTYBAWpwwQ2EB2ycSloMUPzqJzUHQNpiFePmEI7j8GJykXsx1m0Z8zZllZpbjen6IL1pNFWoZ"
    b"T12VZzqH35oXlvMMDukoM7/Or+IMWgXTg9lDTgxaqaRmddXC1MNNHcvbdCz8HukBeauvsEctEfKStGSbylo4xe3DOM6Ku4hI2S5D70IdoF+QjDRI"
    b"FfKLsAM0eDxTwhvlPsMqvfG3lOUffeWk0RLmi16E0VHdwn2vUMs2nsSgPHeknV/x5HaBUpYZh1+BNZMGYz4xrxjVAfjJjmkQrhYXGZkfcObjJF2O"
    b"JdlvTWRWlc6IR1g/EjLENHU5/PsBRhkaq2Th1R4PRhf16u5wNn0u3fxE8J7Fl5zlhPhj1JgeHiU/niLUsS91jG/3jQ03HdeOu5ajLh8fJC903kvb"
    b"LzAyWJcRYW9IYw/PVs9UpACFZqf2lV74OrqojXfCw9OCYtOK3nHFo0/Wg0ZllclSTUK1fZ5DNqvKDLaYdVoMJE80PTkLzSvsqph80iJo9TxfFRYk"
    b"gUmRy6huat0+zQ99zS3nilO49HRTaLD8NJ+1NhSs5wtVkZttTTuYAvDgFOYGPOZjOxaLfxNKLrQrTFTAuHc0rqLfBNg6sELFsULyUusKJcdNZi2U"
    b"s0hNh9Q0LB8Xwq05H0D6OgV2f64b93xFkaS3h/Es7WdMjYnl2el7RZu12gceGx2OLyGcBogYqFW0i+ItJsj0XjGKybjcROiIBYmvy+1KiIE+Y+xp"
    b"wk4sS1X45Rmea3Jg3B293F9VSRxl4wwXYq+bh6qWKCLEyFINPFW0MbqCebQwxmmRedPXR+9sWFzploU/taOvqjBx9mAOm2NkFi7IWaK3wbGjJphK"
    b"n7MmRG7OWcDNcUIHVeggeuN4k1Q881IKKCJwhqUUHCq72rVENZkc5AWn6s/8LCL36bUy4T6Bai/hmE8PPzae/nhqtVPfYxUKhoUGEqjg6da7W0zc"
    b"Xu4k/dIUCofy7JGJq5KZ4qPlNrEmXbjmFOvR28gjbQAI2I7iLHXPRBQTx7YGGsVev/baeXaehZhqFtEp4GFIw8M73ftG55QYmZ0ftvzcUZSL74Nv"
    b"SItjyAV39gbv5W71lblHzrjo9i30I7s3az68JzetdoNmU8/V+fDK0hDbdRONq+Pnl7MVyOXhDNomPuq1K2jEuSjo0zAGI30Q3am2M214jkl5jErt"
    b"euwBE9c2zWlMHqn0+iwwubt718H3m3NRgmD2G+ZGKjoSJapmGHat/EVWC4f0Fsw89WzOXBhjzqO0hfMHntlbHKxMnT4vXMLf4/Dw7u3d5nNjqJIn"
    b"DWmYko01aP0VF5P+2iZq38qqTR1LYAz4+nq+nNVCjlP6QvL7PCeHviEuk6zNixZgPFmsDY/uJ3HXUMt/8CKceetTrubWqi7QkXhhwJ4RR6WyfCAL"
    b"kZdo3fe2Kh7XrdmQneWf6tPoHVNN6rUYzswiRAIX0ScnPK5RC++nKbkxmOnexiGBunWfA3FEIt6IDMrcWXbGG/J+9DHkVw5nRHgjUtJjKV0fPfrq"
    b"pgT05Xrp0Yg5ZcL5Qkerc1BG1OC4iizn8+UBy2aBvVbeYaisH+mXWlOeE6g1f3vmcq9mPpiUr5MniSEY98NySqdGYl6KDkU4y5uwvV7xTaaYEHX0"
    b"8JWvHqmeHlOo9vGCwNQR6fPrEdvCRCxkAF1XJoAD87gORla/ohd3JfzyXikFmh03+8q/rvekJJ6JQjZSHJoMS80afA3GaHv4SHvTqQQMUiVxRw9s"
    b"E/Y9nibvJvEQ0zASy9KNdxseHtxfG17YEZRBiPvjkfsabBhraF0i0avJx27NtgimVCe75MHARGte7WMjXh42rAgv7iGdNNnlcxVXNqX3ae1VbBZx"
    b"YkreU+5nFDTKsa2ZMjrETfMUroJ1XpKJau+WSCVSqzVUMK7yxqg6z+vuEMFRpW2irKh/y6lMkexRhpNUdCL+rnstaJDufmwSuz1v6h0+lmelIQLm"
    b"pQB/cY9SbxTF9ZCPQicLtrH2FPAFoJQvhQOEchyZee63yIVPOhfGjNzA0rB5i3flXqf+jushHYxuNoXU3LJWVIjE7f2KnWuuIUW0y0nDLCWMXvAV"
    b"djYLtvIsxiEzLLWSovHQkccWDp5qqNxOPXS7JMnmBrscPbG7pz7IpwKdn5t8AWMDEmOvpThyxKnhWQ0W3ocnkLzzrScEaBPGBczk1+iGCwnx3FT0"
    b"1OOwmwhOfBRoGrzOCJWUVFx7jVClQfRq1pdyRsO4cJ1p6w98JhZHbIlIlsh+jaQHkY0e0T4R4QEmxM5jnCGWjF7AGeC/vnjJ9UuOveGE20LV+zoi"
    b"3yIig8i0WKehM+4ExkfGpXuh6LBgXRcmVfIKxsfSDWmFW1dxabZXX+c2CDH7nBOXH68ZaNT6yE9snA/zugc3h4Hha+W4Ty2+KKmHYEiLkZuzNnx/"
    b"0Z6Er9pd/hxIysIEkUoqMF3NSU1fbihsMygOsS70eJxPcoL50OIQETdgj6W56mBI7w64DgXhDLtBf3IhKFniaHvet+hCrI7dY2g90cVoO2ZA+v56"
    b"K5fh5WkX9eYKxGDXTAIax3G4olofZ6tngnqtzbw+oKbl6NfltUPh+WYZpNEqi4qPKny7cgp24a/5Zgn0hWMJaYPhM++f1ucdXRc7ScrTpURPT8b0"
    b"ZCvhCDbG974JhHsQRuyTjnLktPu1/MThQLpCpE7U56RNpUugeXuyaUKLc10yMYn98oQATKm7Ai/Txs2XK0ahBO1fRjQpmvaGEwTX30p/cXPvJFzP"
    b"Vv6SfC2VVv8BbMiUY61p7Tqj0J1k0eGektt8zD5BZMlTIkJ0X4Q+TUh0YpdzYVxK/qGgbdB0lgppo36PX1C3eNZLkCEdzEFoF0IIC5yt35JGs+Hq"
    b"JGKpAbqI5VFPfd4ljkeoFxJSlxnxztj2gjNBDW/Vy98FZypQ2+ZEOndswrfQC0nNRGkHM4UZkOT5dG1tR3w5HzCXektutGO89J00HzHmWap4ac5X"
    b"RD26NZuHfFUfdzLo40I+O42AVE+tCaN93X2VaNCXlq9XkcFoXUkiooMvsVq8BiGM0QuFWQiBjU+ofcqUB9enbDqH25E92/JJ3UP/NNtUw4RkJW8C"
    b"duRP20O28uEntVQ2roywl6PhvOd2P19kpeOlxJVxrhkufrAaNzyYKB09mty/ub5+RwU0TuyWUmzpwXgKeRt1TTSArgkLYfgR8Q9EPIfdCKcSyRIX"
    b"sn0JE6JxwkpQ/Spkal9xE4i8G7CwGQeiaxf0lOmS92x07SDynN29rrJ2FWcqVJqsGBHIBCYUT2dNpum72dcKFKUDmQd4SESLXuZMMG80VhLCcnlo"
    b"sHMqMr6ht2zcR16LC5N7sinF2dD1hJ6fwonhKf91ameEevC7dmeYQfUn59Dsi3zUki49SuF2xEhFwYIWiNxNiu3wHje94PATiDJpU84239yMF6Gr"
    b"N0oMsXJVgFmUN2FBUfqb3G1Sm9jnCOlSzMBiedDQgX/wfgHnem8d7MZyfTStlEe+Hqf4IvBTxAXj/WTWYYnqpi8V0LL79sRO1OFe3YlDCcpk7ShC"
    b"krKscX9f2lMXP8JnmKiF+3xGCsXeJ+tAA60cm/gxWagSXpihW56G4OWLJrDzOXM6Z6ocXTbnpfedl1Ut/olY6EgnxDue5YkH6+c2n7c8eNRFrM36"
    b"5aWEkzzsbDYt4amTksrvBBGbGsQqlt3yyaW7PvYDhdmBs+fBLNLzLCIeO/GxN1r3xS/2mXh2XcZMJoVovp0hEgCFW+KnD4tXzxjgDY/LOaxfNxjJ"
    b"cT6Rq/jiZPKabKnMYVvjj+lKKSujRKVEAR5LZlqWBaUhwOdDuT1QgZx6k5WeUW6dUtQo2zlheVWH1kgIdMi77rdAcPHzqN7uYnPNHhFz64ZH3k6y"
    b"i5KPxc9nCIughjs10+ZhPh68tA3PDWRkwfSWvrAXvW/bWLrRTcuhsJ+b5MQGWqgGlW1bLZMquogkHh9yizNf3Cnonpfjsl+PGZNrztA1KMddvCEm"
    b"2FKTaRqLkCE3mXlh6Wl9dJ78FJw7VhCYRLEJxSqUxDKx1YvCthIlE2VMu9XscbUfzydPmtMlwQ+VEqScwHVPRW9Dgjn06uMoe617/OkUfUvwWHLj"
    b"chV1hW3sqxESoGGxrQWMMlRwdvZi2EJUf4geXotkx3MX1iKRbE09Aoy+C55oR0tXR3lQ52etrTh+YmnHO4SOhLMYvbZTLZumf19ILSOanIC4gHmK"
    b"M/xcB7qFzVGGaP4ckIyBYdB6IKwpcjqsPRhb73oxIWd43RZrjbDEfT0lnAytZ4l2sCgxojsY8cTyZ/viNaPxuBUxwl9prbskMMK1lLs80OCco4tX"
    b"WFiKRWDwsR66uydLl1XNxsxCuDXWvLnpK5pjMc+jK4b58yGQnXWlEbUMxBrn76fElP2RyY2b5fbAd3Y4zyUmZH0aM9tRzOqGnacQPomsG3bUwJxv"
    b"5znqI6O571eDR3Qp3lifJ6hTXO956GLeNbnRdzfRUJ6Gr9G408KrOhZhpmHduI6ZtsLl/PQE5rJBeP5Sj1FeuN2PfEo45kq7aTZ7OV2BS1Vd1Y3z"
    b"Ld0T+oGed6L1p/lJy2n9OEGEzgSlSO4779MMLwkHU7MUP54kKxJlL0LVW8KyEcXR9KOgLcRiZfMsJVyv32WRfz7b/mLRdMkqh+j1wlk2EspHVTUf"
    b"JpVhF/WWv8IHW2X5bhSDdd8AbZN9axYljgOcKYqM7tHlN7T3NNq7oRt+yx9MZXb+Kd46qu9jD0wwHErLQ89F8Rpv8HGxT6cbmIo2Nkked93GidxH"
    b"kCy4OhK8L0sS5pNAbFM6kxiqLbJuoVu1QxiU8QwjwjcLajvkJLpX0JwOnZXz7G6Ju8Cx2z2jt5UBLtNEr+B2r37kmEKzyslSIBZmebcuEcYc/Jfp"
    b"VGFEjMbT1syWrM1WuWC9dW+9uiuCWkbNGRn0/nW+QdkVSoY46zBUj5/+nS9odTL3vOqdR7l5T2fyy9VQS9K4n8EfAJZLNOj6i2gunTLwRLAStaAs"
    b"evxa0hTGsQr0MRtXCGyA2qDK5o2kZb1VAEVl9PuA9SntK7kY+KlTm4uN2FVvH+2cufuecRzHmquoFSvc6Ev4FKvt9br34Tb3jzYmnvthaexVynQy"
    b"zrv8dSdH9rV6S2lqvPqcpQfoMgozw1Dx3BCcqDLjSSJO1VGuaJNm1Fq+E3pPNmgDnq8sh5uxodusQu6QwjSP/jqPU3RKTpcDxrC5V6huxM8X7ULB"
    b"6o3DCzBtgvY3gU9V79f4KV6tvMZEZmnmSIowpEml6VokOn5yQ4jnIIGFdjkVvDaLiWl6+WuOxU65U5vBZwqJUbo4RHzfX+9mfCFCW2WUakVv+Exl"
    b"dAjj55oDJV34GNZIRnTRImdUn4BMX7DXtREz0OVLOtFPhamdomKWn4uOgyFkxUL+gbLS/TgJCYouaSknmt4R55uLk1TxukS6dr8+bWbPRat2QnN9"
    b"Sbt8v+uny3QVw/tz1A/v3CTlbd621bSaa6MgG4Gtkg5J+c2rD6Prz22mJ7cHhdc7duscPtOUyxPquwxO19Hru51rnPp63weVOyi6dLKiikrHzJ3B"
    b"4/MyqP0qfE4NdmJaRANTzhzOgGpWzb6vkctsKv+yEYlMlmeKCmCV1B+hUh9sLbBWk4Ytw7zKkdY0bQ5u7BkN1GeaSEEcE+vMGFZsPzoIHWAqS5un"
    b"6Lp3OkpJXuN768RG91q72dQzG0Nqi3RhQyn9cefjTcnpDTCT5X4EhbqfGiovi1DIZ1hjkTm+Rdg1tVlNGK5GBM0EmBGzLa26CTUEriHNIMWHaOjK"
    b"ri+7JDtLDSw8vNNA9qAgqD21MrJpnn21x6e+YZD8JlQOzj1P7RZWlzbNWHgi0EZNT+rdXV5YPkCX2dqHnM40N4Hul5eqFMTmr2tZN5B0lVBD6fM5"
    b"ciiIRpcWZfaUijd6Pjfp1rDHfnZpZttVmb5MYaW4OumZzvU5RHd0519Wv0zlSaE7QlqMB3xshLaRd/4ELQXhayXvatcr1EWA+SbdlRF4SNkN6hTq"
    b"1BFS8cKNsnFHn7sVBN0yVZStV+YLCcoypPonzJy2a0+MxG19CoIQsopV0CwLEp6h4uQc8pmsvDxiogyaLlCWzaQYm0GLKfn2cByyd63jMECjXcah"
    b"mq4nuxH8tGsnD1FOaRS4zcS2lu5CRpqkancKKhVSyC3RN/75CCCx0BdW44z3fyjJKEBdUMaNXZroSy3g7ohM7N08zpvhYtf48sKi6zSy8SnYtSlE"
    b"R1t0A4Y7XRNUdg7fBvzsVrdn7l7MNHc/HSii+vvYFeZzlYz0AbqanXZXSpOcF5g80R4nHlCZVvPM11QHI36nwC4+idqKQNeK1sP2WVzzIrPVVMiR"
    b"UeRbNILYdtoQu62Wsl3b0CI3Sb/OeLdpWV1a9xI0x96WgtR70YK1C0R1bmtlKlStPvO54uSSVLfB89WhVOnVfu4/1fEmKjRGgTSQxJtocYbmlnfT"
    b"rDreKY79ZcO0gkHn7ez3hTDqr2ZJaA67ln5A3ODnjNmXeWm9dOaEhu8kuu3EzbW9c3CDJZ0qdAtW5ec5tl/G/URd+WJN+GZnpCdoVi7fbTeVmnQb"
    b"cAYDNlVcj+B7cilpLngkRzJuuoYg8vVlmDB2KaqEqIAXjNPDt0p+4wc+CPhmQLXWiAelQ60beaYrCchWHJhXqVo3f9G9ScoNQF/EIti5kiLidi2X"
    b"ROVkdwkkB1lcrjPWomd76b5Izq5TLpgvZf4LUvAks860UXsQ7RU0B2aAS+84Mh5F3bUY7GZcFsAsnSUc5EUvbpwBWoA0PNKTjWp9tiU8bglm0Q+9"
    b"dMyoxwtBPD+cMdD6RpJfXMH35cn2d7qBENWKU8nhHPvinOF7umQ2Po+OY3JBbiH1/kIjRlCVy8uAVu2MMB02cbZJnBCvPQI7nOCJPqKdveLQcr5c"
    b"r8ypz5X08STSUZ0gaUUV9KRokOjGiq4G3NUz0RMOzwG4iW3HAMF9EMoZBakeGZywWz0uWPa0EKeLdQd2EsWrxdwdUx81HTfgaJnjX9cn9RT28cjO"
    b"G9n07TQOoIE9ztVsIgR17wji7IdpLwU8VYhVnGvnuTW3h2DQ6BHTUIPuV8rmhfTQfXtTAhIbajUdbwy9VaTeu6+Vk5GA7Pqr9YKfC7skcTObQ4Hl"
    b"jVptFDKcxe2FudebqRon5tLyCpwTpdonxi1hoCncYkNY7Perzp65UOzFlvUp8yb9obxWvLYvnN8+M9x1skTTBhTSQupx8MdyNc1YmGMb5HXtuNIl"
    b"cKkFOjD9gJltxNTdWPNgQ1sDA6I7lgznshHYcbqgznJOs+FRHpEvCDNO9DmUphfSEoMgJF1RzMVZVJgyIhxepOpcNEqUanuLUTSmHb0NsKFDkbU1"
    b"clSj5atOk+sbYPnIibQ5ZF1Ep6Bz+063dcflkWlRJ0q3ybkLxZNev3wns8JZfLJPK+Dr2o9DbTz4uT5CSaisYLsam4qXE3S8WCFI1SXoX7tt40Fl"
    b"CsfJFphVnNncVtlH6TDGyFYRH88IDNOocF2o+CHBVtE9lbrKQOVwRUdJ1tPeKbt+iCcyemonJbCd3ugszjViyMhpMLk67pK7EvPgi00xNm++s/uj"
    b"0JjuvMnsIdrrrM0ot7+I4hGy0nk/xarACjkjw9nAyiNf1Wfk2fti4JQ0M4a1/kxiEz6aBKfTAHaZikNiCV9op3ll4vZ8vXSr8o3Vtsyx8K61Z5hL"
    b"rA2BWPQ7CWBDSaNIN4YbVqX42rkJ+hDm+3Qc/emZaeexm8vovlrcoxesiIjts0Q/BNu9dhOJ+Ap2j1dD21hdvZxuw31Y+BGvVAWegEn41rhiAGbF"
    b"QMAdsozs03Kdea6ymiorkBOgtRw6PkFNW2sOvyR5YjS16UaUd/qbjHRkcU4TxhFWidZysqRBwl4yTbjbcj5ICA71qHmL10dA7puDuiLnh4Kz7rtT"
    b"NyJiLQXsOCjncRFTKPOz0PBytk3mbG9kJNTJI1fuXshGl+pQ6IfNzVEOvlscUgDpN1k/iWuekhuiWG/XauXy1ryEOOZ7bIEjo0mJoRAxmc+0Ux8w"
    b"tlowep6CbOaZKL0ytd68NuR8x7itmMxr5yemOvJwkmiKwcscFDvDQqFYqL7SSNYJwjD3sMJPOUvWR4PiVu1NfHC+uvrWGuaUYncuaPHtdjiVg7kD"
    b"yi/c/fVkW2HF3eYS0nLrVgZlo9kemRXzvBiprOksXwshtpseI5EhN+PwsykKWH+ZBN9E821sbBxN+mjrLOQhPOj43s82AynoYpLTAiDUfcWkkKjh"
    b"OJ6dbIK7x41+XT3KfQn47LsoV+fkJc7nntZg3i1YZDBffkNmvEL3punYbinPqKlR1LmYKFQVu25qM6mIU0PgdYVeh+laIyV7UR4Ci6t2Eyh17y8A"
    b"/HcPDR1mBfRB5DBJkFeBFt2OfYg+4i3MSiAyWeKh77iYI1fPHM/aBU6FLE91/h7Y51h73Vv3WjLUZZl8SGW9NAvbV5wqfYPz3Z6hWyRxqV+qlyFW"
    b"/ewaFmboV1JLSl7zwNnhOBQf4wnLOy03TEn3Y2eF/ene2JjS0kPca68vmYZVt4xhvcqsKp7EynPdOJvOzrf2bGXU2nqmrKyPKDfSRr5cUURDswWd"
    b"jUDh7PQ42swd9brri+clbkfexK1uF8m2fxpiecIDgfXckdUIgSwcw9ce7evlIw9eSvpiupCDSuIPqMoNq7hHKcNB53WtlP68TiMkxKHu8XbkasIK"
    b"y8eRhHxk5FeuZq5aLGmbdw1LFiqvTsfCyHAvtphOEnsTnmpYRb0rOc9C0jh68k+BuuJcyh/UWSVshx48c0DebyvEbT1FyW0QucsNf7gH4mFGWyXp"
    b"g8NMKsPPcgGnRZUWyUmEizFyp+WWXttoTuazs+gh6dzGmqBgwGGdJ5mtFWMYrTmNCWXdGOgYXGGRLzfmgBuhaxw2TD0fV4p7OpDo3TgAVIs9I5lM"
    b"ja8zuUiDafpdjoQvhTpJg8Y1AilyDH2jbwSYkV+Uni3IHsWo3z9eDM7f7P+brPPYbRANo+gDsaC3JdX03nem9w4Gnn7IZjTSeBVbTkL5/nvPiTAp"
    b"fMHwr/mTfgc0N/rtu6Mhw/elyyIhqZGnrsnjFlkB9Uwbho8nCnAtaCoMdqqg7szrccsmeosNDr8s71h4UXP40yKLbui6KivI7QYe5cMQbnsk4C6v"
    b"dlE46GoAmegm0NlWCBCQT4j0liRlnpfHuqrq8Tj9vEwn/V3UvwAdlUDMC6fBexcczslvXlXvKmrz7eCbslQX3Njx0fUO04W42rwiZ7f76lVjFWwq"
    b"80PPiZ9hspKOSqYJwzbV+XxEX6u4eBrfvK5N3iEhoX+u6klwKbAKmsvTMdxv/Dk9rvim+HJlhEPFxtfXvTgG8axypypb8RVY5XsNwNNfuSlw3feM"
    b"yJPr+i2LK4YYdoMI8UCSzHZdDE09nHqW1GUa6pS6zK2hMKssK5jDG4bYNmtjqMJHlmWWqzM91KOO5NpztX1YlQWOiCtJvLyo/tXK8PEUy88cEemi"
    b"FCCNHhzQLmImeb0mtpvdWjWA1+0avBjrdEDedpaEzDtMAgZ/5HAEpr74Pt6pzdNH+mN4QeAHgiPUriMzgkKCqoh+923Hk3va4PPRH+EK3ofgyHbn"
    b"2izznqpGf1/e6F+g4MvfQ/77GGBXcczntxzLv49J/c/HhKvs959n5v8/U/yx7i6M7rJJtFcj/ST2cULkupK7oRkXNRi/E3m18ucUM8Nt+kvkAB5D"
    b"gpG0aDE6MRBcafFYjnkmN7gPA4c1z6GMuRSNbqIIZqzQGvwmId2d5Y6zGUa3mirPBukoiXkEb3EE9ssDg1/z+pNVxBDIAF/Bg78B1wXUb3+ydYLv"
    b"sa5s5dCzXmjuQq5/kN7WMx2gkPeZlZt/imyk614sd2C4Wlnh4e0398XjTpROJFwgdHr1BndqTx/JHqtMKjssiDSB+hgSGIf3PEEE5ybf8wy0BX4V"
    b"TDVDz2yjpV/wOIDvZbOdxue7SdUbmzM59rctsw5WL8SzWBbLv0usLbGuJp1RKvCCaQfPW+Mozp0dlrfHy57/yOABLaK/2KPmOkrHCM1TAKrkyL4l"
    b"+/7Uvdsitsnvp7W1jzEOewhZ/0Mt1FBrb4FVPF67ew4+hxmARUrCgKBSjSHicKOuld871W1aSOiLTuVKJ0wFtHiDomDyrRgVIsB0b6K7sqB/ONbe"
    b"Qk1puGpSuapTK/udc9aeOuXORgWicZQemqBhi6yh9QbiWNx0+HFGGtklYUM4kz0d1F+fP0pX1nF4rKpXk+eBRWracfkofEgthh+ppvYKq6QzWlpx"
    b"ZW4A9qMimhPwyTTwZQYElw4RLc6oSuSFXLoaGu4ZMPPmgnbouG0injGi4e3VJBOm2PusCHmw6V00ZWZJ5/SY/2p7DwhUerE2F+bQiIQhDTmowJEA"
    b"4JKxb1k/0zDQEHNuLRBw5c49edHRpS0R4jhRqo5zv5kGbblcv4fV3vnQrJPVtpgv1mZoQi691U5tLPiY6aeVK3nj8768uoquhM+HwdS3u2b4XRCT"
    b"o/Si05dke1fuD9xCTkmYmocY1rDZTYBYR/rKSjMquvyVxQZ+yYzkjHhvIpZytC+sKOMqIwHJwQpm9Qqyc161316MeLFzJt+ONL7ut4m8rvQVtmPS"
    b"mGby+5uFn76i5gRR51qI4+KgH75O0b+rCMKgddC3NUFuwTbl57xZy7kM+GEFoQ4/B2p3vvWFb4c5G+yo/Z+b2b9L4VjBjg3VK/HUaXjN8gzsWeK1"
    b"OPY4+K0HtdGVXXJC9WWtgUvwTYbEghnzyYUhbjkhF+lfjiHN2duPqE0FvHcWu7myYTyADIEDxDp7zpv/LsnfqxxzhGyCtGWMSF5Dm6BHD0G9CLPk"
    b"D7NCkd8Fp09m8mxSJHN7es+vjcZ3SfIuOMm8uhqgVjWac/3wk/equCqCLEf3uAdWCrSco4U/x0iojgEItAhQ4jlrs4GXVvvFO56+LIe3H1oLuq2k"
    b"TjL0SjS6phOIATqIgBkzB3DlbhIdh6fA9dF/TOMJK6AsDx4iohOfERBFw4TsgZ743ey4318oM3cSTZdwIUxHJToQBrwbnOVSBNPxPSz0Cdwl3UDg"
    b"HdWaw9RgQY3TfJhYPFH1DzdDAUG3RKQCWz9WAMcNHtrBY/VSqXe2zY8Qj4J83kFxur+xmDxgre127filCRpaEU1JdNgHEOyM6Ki4R7FAuUXOwuh6"
    b"uxA24jC7O8Ytl2Hh5IjrmfcoeMIbczYTHdWAYlV53ud7vObjcwesw9f4hYzw0SU6/mZ+SsDSjE45TECx5yObFQVjhHGVSuJ0RnZGm1q8YR2NzL1u"
    b"he6W55IqU4CBCFbeEzUD+hPXEfaVRx/O9bumLTBxKJscM1DszqNdvA+MypGTq0fQKXVa1Om3RivZkNHoBY4vGEmUaLzPADF9NfVL30dZegz8295p"
    b"wH0u9PYVy8CwbGDRPdN6KihjcR+fJpsx8ukzieMLBplhB1R798li/zBfYwjwVtAtSNTYHmSmfdb05gbVXoPBUIhENp/M+L50UCFJHvO4N5JlQLOJ"
    b"S6cXCQ/xYTQ2Cfokiue35pPZi9bI04pBwfCJfftGIF8JvpSUqHOSja/V3VLPD4s9IY+2zE8Um2TYPren7oiERpMhsVEk92xAFHnQohWLvYUwu2/H"
    b"ZGxmsiMFkRZffE89QJz+jMAF+thnpxHaenDLkqhmaspau7mUz8Hu7D8ruX9+0rX9LIwpC42pYmajHaypK++qn2GewTKkGqtYvvGmDWCOmovcXhoW"
    b"+ihpc05M+2nS2OE2EoNmqd7GiuGtKarndt7SeIHDKAWEdeb++OwwrzFv/aTC/UpMQEi6C6Cb0U8t0yoUFVqGriKZv7Wqo6hrIbyG3f6a4os1N3bX"
    b"mMJ1nTC8kspwRdMc1WCgHPB5OhQ5xEnRnTisOm/47fCBG+fmfuIb7qv9Y7dEEjeR+2IyaiS6jWQNjyYyR+nL53im2aTzTDGbtf6N5+uY4koIuTwY"
    b"NV8f4i5c9nmLuNBoOiHCI6v85keqWHgG6pDpZhxk8CRPmlGgOhzi9gJfR86gQxuZRPd7d6beJv3dK7tX6wP+7b0rPnF8R8kvlYWCOxBAaNHVEnEK"
    b"2zNVS3xZ75cDzPWzcB/ApXG3gnXbt3xMZxrX2xB7nNSjX2R5B+ZaA/vvMjHvgx6eTAEUWJ0UntGkzd794icnrflhmLpbS+qplgBIQerQoBHZ4urm"
    b"N/0en9wA8RIE3bIo9Ln0wAj1fxDtZcajte9KMHMIr8Pi5DXcy50zA6q82YmWlKCvNXoIBk3gWtRatmIHGW0vEGrrDCqAevajOgIDeOR3eUt0Di9o"
    b"wgYDS13GIILMB+AKRqeKSZpL4APxYiXzhNCnh4orBOzBcwAnpR+UyDuXJ1XJ1WMCoMVOKs+Eo1vrZy0p3icfbsFafsDI166pHhY+4VeNllydWPyQ"
    b"DCEGnhdKZecXnUGSIgoapOQiRUiQuijwff41H5DcdxBgUhnNmxFg9csCgQIFybbFVnyzpJIs1jRHogjs2sZCJX7/lUZ5ERC4mamE4gYy0viTZGDK"
    b"AAFFFef3CgmyQCwUTdCdLEGYKiePDsHDeg1xv1IA7OVx30JZFRB6URjW9iyuHL/R8vGMTwL4pU0PN7/lyDtte+qUjYRC+WZrFWQDiuh+hvZBj3Ib"
    b"ljYd26lEbbKrFu28DInGQKvk+Ac0Uo2KuQW1EDQWo8U29ZXIiqCiV2qFtKI1MQ1kGBEAYy3E580UVERc798XYveTpk5nhYCJx7UpqzfmI2kEShEm"
    b"bPHKTy2PGu3TWBDHdisDI7gdjQFAyr/9sRLS0VX9IE3cDpQ6ZQukSoa2VyR8yWaDM7VpEP/QOYqeS0/STzArePvh4q9ryNABuvnlGVRSo3EBfVe+"
    b"6j/QrU36BivozzrAM5IuGDt4q0HWuyhPfNxCJTH7YXqiiZL6bCrnNFg7j6zBTKBsXDK8QdsSyQqbPAQgOdj1aRmueZbaAGPwJvl1ZJ2YHCplTWpe"
    b"R3D5X5IDDkftwM/cZ8DWHUX8GsT2Uz6pMPvXXax0PPF0pcoTueQDPjRmGC2y+pP5E7biDGjZa6T5CHCl4kLejq0VGemq5ycA4DG23zQ9rhs7Z47K"
    b"JArJ5Yf4gvSH4ulShs924YMcBDnyy7vomYd3A322wlRuOtolESwTGHTkH7BHlhis14vj02cqc2ycCgLa6mLJyjs4NEeuMlzrBu5IHQNnXzkpeXYH"
    b"DB9CtqVweOtNVGwjJ9KMAVBuofhzO1yPtF+uZULqDXf/ePC7ppZeTYyGwrwOGLe8oImZf6K+rPW76BPWobGiGUdK7Z+fY9jQKf2oUwpCqljO9mfk"
    b"x3vu+yT+BgE485UFgXvXKEE9o+5SwN5ksADgYxiROG25zGgDf9sBIaH1WqCiMPeeXHc4DC/zZ1VoAFG0fP8CQbPqOhf1cZMKTK8FRzru/KfEXyZi"
    b"zXyLMd9j6E3jh+w4D8/cOrJPRZIxy8cYw7PN38S+6Ac3BvhnR5P6wlR4tR4TMvqP/JH2E1v02JHVwm1sAWMnwnd8zGW/vqPy7V6RMPmiHZJ6znI2"
    b"U+WfXCcatAR+n3WbpfcFPFkqdm+WKMofK7yLoqCTgwVy6JnlbWfX7wJt6gk9hJcM+AcUw1oNKoWphYIxyLja7uXpO+LgZZeifVXzPYHy9rYQjZrZ"
    b"d05XXuFxak1l6Qarh12etE8pjGjiX8rhrKtARNEQmXJvuc2L573Uz7mANF7LJa4FH87CtoIEY4D76356hfusUzGeeJRhazlUU2g/LVdwmfgadTLk"
    b"1Q+9ag4ZPuhJM+H+HBHKfwTxIQ2dn6ujbWOezpKlnUVtmtewcT/6Rwp1+aN9fhTnq9T72/SmRsaKnnvXhpfuVwyi0epfOB4Wbc56IPIk9Dzn73gi"
    b"3Pc+3Ny9x+7re1wTFt/kWAJgCpxIyh8DQHifb39Uv2Hgh7uLLFhHvjnda1dZ8YJrob0dEdKfAZ86IvgwKYms6VpCfeHvvZBYU8/lQwZ8G0Jm3QLI"
    b"Uzwf3YSIb2g6WAZU4uqLSZbVNC2fdzHnVDkD4brYfSXIxGpoH+ZooFDk2VRjsuWEnHSZyahAEFL1Qj/ZroEuFS2EVmYtLZ8uStBqByPBy0Gzzc6U"
    b"/8VbNk/TcjNQ8KERtVm+bCpsb72HN5la0SSuRxzjX2BHZ3p9RjrIZcDNb4W7xfQcj4GzBePkb978vllNHrIoyttidFYj1g48bgKn8A2ipJIZOmLr"
    b"/FTz3F62/kiDlPPrx/UOF1lFs9zbqDmiw5l+b8W7P/PhFj9twcvXqpRkczdnwfmWiB8Jfpscp8RuKyDwuC1dPQdfQHrJMCxtAAhI9B5ZsaIIR7r9"
    b"OOejGx7RoAiC+J309qbw5KJXOidpW1oamjBHfweG/30QgfQ31pvb3PMO6YuDu2cKmCLeSuuitb3P/UxuK2VgCp1dJi4CtPr7LZ8oTuoavTG77puE"
    b"DVcmgIChJ+AKDGvIsHYneggxQplWhNCxG9nRFBYDst3W0jL6KF4wYeM61bSll24ug/nzVpEzfbSOvKT0IcfW0wUqcaC4tmw9ZUy41QpGZMA36H+P"
    b"VhTNZyeCSlRxH3zBFbr9JZJnavS43sS+6R2eCkBuY9+j1vRlataici6E21y8pg/sV4D7eAEjmdCrqMRJFnyXupJuwjyhgoaQAZ+wU2gGmIlNU9jE"
    b"D4GQ5wbPadMYLNeGIH2ozcRnlyz92HzAlS0FcaV8qJ+vuVzWGgTED/G2zlFg29VSbXuu79fvTvq7C/cHkdhR5Q2kPjgxQREKdhaA9nZYH3TQvwCc"
    b"2JPlDKoCWOnr6PagOzHm4BEHuR0yG5oim5DA4AUZIOvoIzh3/yULgEF+ip3KTyL2UudcEix0gbgWdAa3Kd3D5e/3BF5q6M+V/QyYX1omBiCdjYvF"
    b"AfAt/aRi0nb1Bzw0qmtFs6A0sGNP6bPMpS5+eRwKaZJObavr2fJaB2EIykCnJ4sl0VrGM4mBc3RQQmJBv/dqkBlVg0bnjAEPlOnPu09KkhGT3qZp"
    b"0H2uVjheLLJu9nDWS7Jgu7APfPCXZfCNU6KEijhyRK3c013jYOxjT5UhVCg+zq2nltqz29CcVKMd9H0XQbYwBVQH9BcDyNjj7D3PsiHmmpVhplML"
    b"F+dLnlre4e47KMdnDZe9ojNwzIVm82gdu/J6O8qFzWh2Ijt1lO38Oa6OGLXZghLmxDX6qXSFkR2nMgdcQiKp8vijTIjpXSMpVvopYnddjHGDfprP"
    b"vUUcuFw1gthW5pRZqKkJYHLIjqrI1yiEhJBa6Bc53Tc79OsiqftLJDmu/l3To1BwmOF0u3SyzyIhgglCLslfjTDJLKTq+E7FbM5CTlrVDwabx+XW"
    b"3mL15QaBdNmq+kWGtWZr+tqidK45fFLpUJE7xClCdta3k/EmPN+efHvcjcZn0h4aJ8BOX0tIC7oec7alCEwa0DSpBP7TeAQULiSIopHYWTulHoNd"
    b"ZFYBGPh5dcUAAqJohhoL2HH5sWta+ZksDI/ZrdOMqlnKYT+SIJ+a8BRUfHnTKQpvAMZIiaHllUhEW4Qad0Ypm3z2peV6cdFih7w173r86QkwN/ev"
    b"xu4+36evWIuXXH86nOYSqKr55fWvNk938PMomv1RWAqXPU6zKHFv+yHFuH6MMCGSddGYeyZ+1z3LjXm2x0c3osjviPyKvdFY0lTGP6c8+R4VfvYP"
    b"iWl3HHMhsn7L9Rin/o77SlrOJQUteN5YWodTPcfC0vE3qsGCmCm154fCpoEOxd1fb736jxGO63oNQ64ih3KiPWYuJzO/hjz16yiwqLeAMAzBaEV/"
    b"f0/j0uQqj32gXL++frgjq+9eigCHm9yDKn/2D3286qGJiCs3xhtce7Q0pC6Vq92Ahg1VEe6G1wAYygBC2JP67hN1LIbo0PUtVbJClq8Pf8ZfmYJv"
    b"uhihP+hQ9VDUu7R1g+S2j+My0d1HTbsFFdUHr8wN5c/sNXh091E34vbWcDiHQbX6jDQaEhXAZTxB2D+ALhvbwrFd9RfXbs64sECQmkUROH5JznYR"
    b"pdK1cD/ZjdGcZzj9eYeC7O6tSalVbv/qDikqLR4N1aU9K6lkotvI2nzDp1R+hCZLe153E6tgk8XbiloiuKgVPpWRv8ouEtYr0yqgETSXGau48mwW"
    b"IkM2LLo9mcIexp4bcAhzTt66Ntzmf2LenujKxmbp71kSKROZBTjU3HPpVjbtkW0T4Lrd4QNPHwJhxW92/iT3q/kKYR3zb57NLS6IF5vAudy4/lvH"
    b"nLjb2XDVNksxV+bDELEaYi3mQ0mv7ne1yjKNjqgsvwS5luU25jcmScTlIvsaEXLwPU0whYV3p1tDct7DbgLfT3ZbA3GsNMOq2FV6VmZoev7ab2YU"
    b"OhIsbz5Zp45HplWs+MM+7udyScR7AEI3Uvh7l3FvTr08O3D6uMYA8gOSFbJO7ykaI4LKrdy04ZAAj9TKQmk8Qne5gfNjY1LPaMGxNmb6oRaKNhMn"
    b"ybIypIJ2tNWOB3+IZsldafop+xhEDURBT1OPBEGHJF/Ifp6L8O5V1CxFzIg6uQlHPAhMuTPJuD4tVV/bWJQO3OUW8HsRpmgD9xaD9veZNE95jQee"
    b"83Qnw97WnHVEBv0qw9maZxUpGXg8kOUxEOSSlJ0V0bgyUFQhd/fhMxaU382PRNWHuwJ+LKIpsIIf35wJr/qHIHgJNpx9b/Xegm81pG2E4CDFQ7b6"
    b"GgUGUumHhJoeTgo4EGNwE34tDR2nCp+Y53fFN7aQkKNzu7SD9AtuuY2M2t5ZZCkQIIvMov4torgE6wtKU0M8TviTJ7SU9TB0rNQAjgg/qhKwKfAk"
    b"3LyQnyWIMEs7vr1wgUEG7FaBluSaR79CNz0pjTbSyzXX2t+Yjj9XvAGAq0jYbWOOm0ApB0Pyz0U2rKpMHPF7j4atDwYewkQhX5NTr02O38wYBQia"
    b"2oZX7lF8nYj5ABFR4fRt8r5DAXz3xSUc8d6MgERhGLTQffDGcb0mCbYbdgvyuDNrzFJDuhF4NmY9hjtIdYfLGGGo6/0LFUWcZSiIADGDG4f97nXY"
    b"uClzqQU/AAEPnS5Bcgkyo3uLmQtSYD/sPlSpyP66fgEIgEZ24A2Kcm9OYJjP9yvE3refhkHuYx0YiDgpCi5mXiO0gF9OpFeBpryr+1u1oakKSN2T"
    b"u3cj9MLhpfVccYISyKbNi+eyX8jI8lcZF4ts8xK+1SEnY85vP2m0YBFU7dtoHBASKld+empMT9vqz9F4Wy1E9PcYhXReQCrL4Bm9ZZ24ZAsHYRRQ"
    b"WrFtWm9wkrcMXqPDVkr1Sk35pOercpOQTslH263qhJu/WyCeYwC45OW9dbuhJ1Lr+a6QDQMkOUSnDKHzWZGgC58shiMzcN825fegiSfuV3E6vGa8"
    b"kGmFAGaj3Of5pt7fTSMvtYfdzff6C7tHOvNwIKbvgHk3OhmuzA3IK8V6PCeNSi3Jx5ReXlZYyTtkLb8JTbJEKvSJ4Jf+GIjg5JCQx1EnzbqFqdi8"
    b"UZnU26E/vvERPhSWGv708iSsfkMCubXKR7gLa3+w+2KLiADn9JtTQIthlMCdj0DoQ/bCZ+ZhJlp3IFTuJSX0DtAhxtt9CAZozsvUzjQJnxUIbswL"
    b"DVj7VbLFMABYlAQ5kABYytmvPIgOPNhaD0g47CIcZPGsuKEA4vd4JgxVlX+Q6RsF1x754qEStk4XBGnt85OD/knViHiYeYikKe0563B0r/NLARqH"
    b"+P1xq1qC85JZZNQvmioQgPdBM8BziTRSZvrhHdpZBMfwExsiBb9LGU4drmsMN12rix/RG74TFgBYUVuOpqcHzCWrp8dG8bEUej5GHevnIc+zhUnZ"
    b"R2Pz+q7+hH6uF0+ipKHP9KwpUll+LGKy+O2mN++CFUQR9Q9zMSiLUAUrbDaDpsr4uwx/2MtaCtadxlsndXnoIAk4zzBkRxqAAYdj1xlyb9ct9Ov9"
    b"sEB1d2JrCOciVKnLEu8nN97oOw5z28jAPYwhFjXjxEo2X7Ls9ZH2d8TS+BWA4RUwEGjB1oV8yZXuX/7TzhBuwj0jwoI/Ndg6UIqEMRSHjqts6pMd"
    b"+3tjDRpz+hJlcH+wnWFGHlfF3a3b0cYbFar4hlnB69uyA6Qw+ssDOzjXtjH15YIUHeAvrqXoUeGRb+dCbp6vheWylQ5d94O9i+x+jv6l5DM/2JNb"
    b"2d3gt97Y71RmJjNmuQ6cay5PeV3Krw55dOU3hyfx4V6qP0GzFwai0zpCUND9U4QC+llykaxvfa+LJOuQFGuGXyQyQiF0s4lWKQD79ecylrtBQ+Fs"
    b"IF1sLU5joctvijCCBPRKrHSigoXe2WOsX0bofjXmZzRM6qpbkS3+nfGi+3hJcQ0La+TjnpkeYBt10aofvkSF6fW6L6Yr8+VdHayvnNLCRR23Ep0J"
    b"G3NGv4aO8VGIDi1OfkOto3KzrAWXA28TnEJcpWV/c9XP6K6zQpsa0EOsNab0GO+2yQZq9sqlaHfvS5rXRvb3o0lfXhhu7U1JR0U/4/cONgm6a5Eb"
    b"f/aEq/RnIP2Ap3Kt3gqlpzJgMMaFHzCN6/uxrVHEAorPu9Rq45d3RrY9Cik8ehN/s1RsdMkj5Ratm9soVIGLrPhx8QpzDXJIcnTXlCa62+GZc6cV"
    b"zCct+FTZPteUOkJ2GqEgKOO+JLNiVd6yBghnEvjHUVI7HQb+F5nwEfGRsh07BosclEgN9ivX79N6Web35+fUhmgwGqRnh6xxiE2UR5EvRYGiTr4g"
    b"a8UVPEBt0WbD8cSXfjJL/7w6Or40Xu2cBkqUf6SCZGPQpQ07eH4SJxs6PwR5U7WWJWupWaYHRFW3wqMmqd0zSTI60ge+AqboPUxuRFsBdCNTK/3a"
    b"8goJzW9AhnOHxZqNgaFmgee7c27O8MVyb8a7c6qrvHaCKOMmGVcceXdFInRE+GedawMN4pg3Z5Frx9IvtBB8yMweWZIsbIXBr6xvhE9h1ftozZut"
    b"zAcuCnlGZs7wZHKYJ7N7cTy/zTpftgrDj+1UqVJ9rip95KxsptGXKiV8JoclaPA2Kg9QCLC9mmm2T3WGezxy4UlNluESKVMmBl1ltwH0JDwM7uhq"
    b"is6R2YMsaItiuyxuks8ntgyMeslOkH/cLZ0Cb+dWH6nPWc6DnIQWf/n7y7k6OfsQPrBmEiZtoqyjD4UUiHwo6abECeZVGxlmmrRj8QBPnz9adx26"
    b"5bKidpZG6UP193f0niHTAeqbkwB0tD/im4YFrDRJckXItzuf02lmBjOLTgg/gKdjo66mhSy9u9R88UoB0lD5sNyX8z7HohfAApHhFTa7mbStdmfe"
    b"6DTnO0b3DRvCXBQh+zHagnGw5SF3YECNNRquT4GMhckQWabpRBY5XCDiPxu3wXGZ+o8iEJ6TfpT6taP9jZvF8V//Ju/B7BDiIAYq55nviKnSnUhK"
    b"X4YqacYqZ0OY8ltR2SqhNVk/wmbZh+Zj82wBqpQG8BLzaR4xcHOpEgF6Juw2byUsMb2PtWoNeyWRyXTCpl96a+1Qh7vorqi+/Le7xVK21Ukt+36u"
    b"s7odWs2RCfYSOdK4WoAXRMuFYk+UeDgJ47CMdZiBezuN9pf6bX6ztuvUfxMMOwA5IxVMEzM8OHci3ky93LdXNxqUiu4koNAFKN8z7e8VCIxwSlq5"
    b"AOpmF2hEsaACBJfNKGbDHsNHmSTuyuYHjAIII4YSJleC7VAzs7uo40v62An9nHW6ggZSPDfsgCbwGhXD93Xz8gABDuoGeD3ZOHiawZj5grpKe0kf"
    b"xByinydJAh845C9OZ+fDal2lHyAJKtaaHamCXfnBqEkcsIEI6B+3ddNq/4UOmtbI/ttSNh3zTfJ49y2Jd+z5orB6Rje3st/6NwyMcQaeIVdSqHfT"
    b"qD7Y34fB84iDqIUJP3hf3jtaD9SaxEeyQNYCmiA5nBaAKnOPLz264cOSJ1vjkiCdf2DmbYfVJknwKPbEXiFQ8xYQMIPHgeajrV+ak22rN70Rh78y"
    b"9LGUrDw/6uIwRpJvgprycDLZQB6S648W2MovWoug9XtKMB5DwuLLIDuTcleU5pi63YP0iWwyCJmBvG3BFMt6WXhXyzOQ79jPWAGWwsduaGO75h9g"
    b"2YZgNMZTuH/IN5wx7JkVJxS/KSPOBdC5wxExwmAz4+VnB/a29wgXKLSeqgrIjAMYR6etBN0WxC6onQ5aEztZ9t8NioLDeTx20in8eoEBMHlRJ6o6"
    b"GnNl+CTA94ZnwF0MLuFPIXWpnuSsRjvMZyZuk5RPglKkZXsmQklhmZkn/AyBkevb8kSjJEVyothJQ9Q4sAy38SDGYqwuWsqjDuee4D3nUZzVxCvS"
    b"SQe776hwtFkcNQaCGxY2birJIm2PWxfdd1IytzoZwUdYup3n9Kv/tn64hpO99kBAPUYyrUOptUfp7amPjPfox+fRxxLMJgZPG4tSx327n+3H72Hb"
    b"veoY/iUNkXi9tV+DPRe4mzVTLatJxzxUpU24vlR93cjgU8+ldjfepuDppIVh93SLqurfgV8crmkz6xCWVcVhfKja5zy/mPZ9g4464kyGjSQiRZTX"
    b"WfKp2JZB2G8v0pY619lLF03LMeMCmTIoTkP+ze3LsFGn6q7cwTwB/mYzchLbCY0B/ZZbonp1Y2p73iS0/HUvjNaqT2I+ouiHUAm9/QYqYBt+bmIQ"
    b"r6Lw3CYLuQ1MmtPts7lnnzAriUTnSBODc7LrtoibusI4JmX0yIiIRoxv6e77JsO6FNYPiuTJAbjVlvh5tSEu04V5b0v6QuHhN6E7wydfQqQVd8LW"
    b"d2WYVGt/kk9EXIfacv144Ibfed5oNKHizk2FD+t8KTbsjl16iNyqteurXvwSQww33mqvJ73gRQ0DeXMvetycoJVjDaq/yCTryvUnmOyl1bHbvBfm"
    b"vId6tm0njkWRMhbx911e4JJCau1/NUEnPxCHkCDMrwX9zYpXaE2NwQQzl5ZhIh8/5H9URIC5NMAU5oDmpIu0/iT7B6+cmx1/cvJW0Cz+WowOXla8"
    b"uS+8aC2joSXAnQlK4jDyAah3tn3KiZst6LUwgm+vMa5TJvPsLsu1fwNAR/Mxid+5zw8imeMgvBusD10CIoBN91cvoITa0ponP3dWcvyFNgb8JCCx"
    b"AwBICkZqOqhQ+gQ2Eq76Be/iz0oD7tG1mEhM3oE58aY9ZAx8D85i8BymusYbD99nuBQ8aekFLlxGhR5h139DejZ0bYvNdQ1CZ1iZVWyu+Oz2ExMQ"
    b"s58ljCuZqWgY1klI7U7eVeQKELAvcHALNkAcI4gqgnH9hopoTbT37IMD4g3/ZC81A4Vy0EyxLM3Ev7rZU7wnIc6Y1ICMtd4NWRiOahWdVlQ4VfXt"
    b"cfawPVz2K85PD8cuDipS2DPj9MhHDQgzTbUV1fW/ZKkkcSqKsgJaX9aClyIcP2LCxwCgXq4POuLW+uAlvppx+2PDYPZTmiOJAshIhUWz16neLdaX"
    b"OAjUOeErzefZdBOUbNSmiqE5svJyI5nnc0l3537lU/22o+0n2fH5CcpfV+zWoh7NwfLp14vtkm1IkxcSnMpG7fysIvDaMU65M/ac3I6LV9v0maYo"
    b"tR+wDwtgB+HHA14z8tJK7jlcg6qKCfNEFv1JrJaNctXbxHhB8PpRKDCD1aEvDY1LcBRuDfaWR1l38vbezSUEmPmeKscoz7L6hit6IkLPJuCdLgGC"
    b"F5DJaDzokyWl1pwBt+2p5Qd5T+xTBDSflbc5pTAmL+WIhN+9CJMxXONVXiIbD5Bqawg4Qb6C4z6hjYPQkAergnmKP6qvjAwa/82xuC5KVs4mLaej"
    b"0m/5nHZA0LK8fetHjSqNZ7ChsjFmekHvCnCG47lRkyAMOfnMkIUcpHTdo2yX2wvo4tdxOKnLdHVFfAVk8O6KrWc2msqgspiZCSBedy3WtjU10UIT"
    b"r19ipHn8PccQOFkfi4h8eKLYcp7W/665jWbiMmlk1ZDszysE7Zmk7u6XysJnbO8aKuwvvtmfjU59fYtc7DAeX3V+aHEHIw8sq1JdvhhEeLOe0i8J"
    b"Cfmg9V11vZsKuOM18QCLPxCqgSA/ZwfDZx8vFqMHPLMPPtu8/dOHtQAJ9lwYpLC+/kqPBXquFmKcFfZzmO+v3b8Px8zweAiZYt1BYt9UcXCJRgOY"
    b"sRyCcDnySBjTqogfAL7XadfksBsZLNbNvnhiZkBGmyyvuappyzDwwzKKJQUyZi/E4MCTtrrEwi8al/3tUZh/XpPDwU9nf4Mj9Ynw2GABnl3u7n7F"
    b"m+M7sUR9O+MiY01cmH2eKto1q02ZkvEKrJTq6kPp5FZJSuw1WFAzrn9Lxj21k5Z6bWw81e/7YT4dNbJ26LgZzymiaifZzlvaT1bYwQ0wkhN/Bbs4"
    b"JY2VROWYyaXxQFFKICSUaaBxdUPuQsXZTm/+cAU8Oqcqkpt3YU+PnKmrAptR7o+owRfXSHbF6oI3FQlp0lw7iUUcK+aHbQIuQ2j83gCUrs2zPGwQ"
    b"ZPRM9XwjfBBZhZ/SMAcMW4rvJ0bWH3QRZ1sXLjfhzByBw7u+/fITRGIAml/vMFf/xqGsufKTPKy7fnrb5NRXslTcLRX/+WXcA9gJ4PzKslOA89s7"
    b"ntkDCeuQQ5+7y9NsPg77S7D22pzeP78UFPARXXqgkyuloyePsW5GOI771DqTGk856qBMwkNKAPpx6j7Ag65EmkMcZqfiOGt3nUq9SI6YCtvJ4uFb"
    b"6ApLjLqVYH3/k+X4TptdQWhU8ag67frvDdwVtl6F2vyWpbXhwIXgKg+DlHT1z06Y5EGIm8h+7/se9CDlsVrm+QqRjhTg8H1/0mONETD9Xvs+IFma"
    b"m+nB558Ermjtw0ncRM8YFKLc3z+EeYcx/jmENdLobfEp/YmUteKG8aIe5nXeuQVnzaLD+pfawcWFElnnN4Gpk98lmz82YELq7zELKDc9SeVbm5k9"
    b"ebVM7IYljk3lGdrL06exKY4wqTmwGkgefN2OX2+hszEjPmelfTT/UoZsWmClFtxPoxv8Y5vSRauONxeBMmPAKDpx4UIbEAX4ErCXGmWA76tsH3xm"
    b"pnCW4PabJKsnOPj76xpWk2l0Mvk+osKNbzMBbeJdQkGd+bpFXbAh1ge5d0CE44oIf1HY2dDzwz9m2mSyMlUfllQauM3zK3IH2v8ur+0SixkTp+WT"
    b"Y1uC1kPjct7I97k5Cnzs4+3fbqIH8tfIq1Ooi186oqiHC/FQb6E0/3ZlUEOzEWuVG2Dw1Fj0IBQGIPaizyQ/ctyuaQLJGSeHYiRTRU87reQOvHvZ"
    b"2zl9Nn7cx4xIKuhMjAB1FSfqDzcU1PI4uemk83YpNxnnEd2m1TXK4rNvMgiyZ8JOONYecFmoyEAGFRsqih3oAgyCZ/gLAlZnmVRq7XbpHWT57o4V"
    b"EDYWcgzfFMpUDHWKT1Mi5a0/OmC5BUi8VfaTztbytonCg+XVYbbmMn6XdWq8Xllab+mHRdCFuWrg2x+TrmJXqyy6LZ84r1i90BuzxHata24qA1HN"
    b"NcXsau8+tW/mh8NLYl1mGC3zY2zmjBQN95ahQIy9oWshjRyNIAiFYmWuX249P10MqBvJo5dEXC9Hf3HxOyVIZjwSsDCD1Ok1ML9zjnuSSbdOEfXO"
    b"tuw/IfyNC5BddwpN/uQdYnJQqT0FuI2Kk74cshjfZiXNISD1v9FC0dr4tO7PkFNjMCHdqTSeHCa7J0XXVLqW9fmzXfzZiYj2WeztWb70DMIGeoga"
    b"NH51aMB/eR23DwIsUm756nxZjGxUB5z08zch6bz4Yu4GSHZT5fEHKVxmMsKu6brejiXiHIvB2bwvfyJ9mt54f7SF6/SqEGzMQWNVyWiy/l3g75Ff"
    b"uvhLGUztoDzIWdDvC7jaokLw8/4nkq2n8jGsVpjvFHASfQERjmTS5vrSZw3O7TQiDY1mv+gEjnGdNw62gXXpFRFRF6/M4atlCt8ZXa383SJr5ryg"
    b"tvjgK8iYKCRSDQDVFEr2LbG6Wts5dgBWxUQ8xrNgidhyqAHqyvz6Ga8qcwA5huCB+cNZmvo2QNtBzHxo1+F4g+LeQ9cUftx3pSsnxxdo2ihfksch"
    b"57vkSudUhQxyp+KjL3L90+vDbnpYi5QB7Y3Dn1QE/K0d9zpbZGOr0c8J43ac2B3GfR5q/K5svMa/mPIeBNcpC+I13FYHepDh6l7mtu0dnKBks1/9"
    b"xfa94ytvQcjo8rSjk2QboES0f5GW8BlLHEhBtYpB7C8XweoV7r9dvn1sI3m+zM8XQ4tZPq+BfqZhHF5T8kFdn2XM7SaulaHeV4X5ludFrnzWnC4i"
    b"Mb4v5ZX7xzD8qbk9dwEI5Xe+har3lnxS2K8wYwvof+WKFge7UCn7CU8yUVax3hXD8WPKbfD9gyh0DPx9AmSTWT++eG6QoW2wvEi5eY0i+iEM5jeW"
    b"d0/SP9yZt9JioGy1fhyejrSp0iehjuXKOHEFdp+dXeG4Im0ic/A5Pp2kPFf7+Pz4qAfX75I9JrqRRbkXQ/XAvWGwGiQHxc3ks21qpshsMWdfbGLN"
    b"mWJbLr4jRjGhWfntE/jliNCf534EWmls+JxfqoqxuIX7BY0HkHkaM0XAj8uSMcfg4O3uzfn4TVLf8DxzdKN98iDTEvpqfmUaTzpr7xyyQHNEIM5Q"
    b"ULrQhzKDS07CbqXnQhy3bLN9slw3mIXwhTtrGRbb5yS42zfr5a7e6bZLv4HXVOfBB5TaeOUPZmtLfn8sfbc/FoUxL1b2eUIaRHhPQ7Dx4Wqo/gYe"
    b"1LJRhIWFZPIFBmBMJJAmO5wyFWeADxYSRfNQrzbv+/ubaaVbNZiclpKOGD70e6VwxOJWoRpDLgBtu3eNifSMgDh5PD3rknOGi3L0pnAW2Z/WTcLT"
    b"05NiAO7vMh+iWMf0wT++WM3BoSV6bFoBy3YcrIpR3cY4IdoWj9s2+DwjVFdD2fRcfwZlPrszzYq+ljJBLUs/FieXRsEQo8dVpa5pVJ1T2Mv8llCe"
    b"Denwn1n2NBgddF7CxbZpJz4zpRqC9ggpw+fHfdE5SFDsoFwaNwJGH88CO+RWbPADlvbdV2gioF6jSHlTKKhjJhmk7Ro7nq6N9ZT7wgVtet9+6UHj"
    b"HsbvsVhiJvprU/V3aHU7BRAVBwtLbtGFcKIkm+XosyyWVWHLjqc3xtFnb2lM40JudNRs7E7W+vEfKcbIWhQgQjVwZ/vQBfagj7bJ8iQwkPbRwo+p"
    b"gh2ckTs9xeC8rt8e9G4LAeigwCybGM/PCEIfDkwXkiJLVEDHAIZ75iQwTXtcKBsCniuVCjQ68IVTIYAnlPnRa9UsMbDRmAzd63FZexbnSOa+C6nd"
    b"ZD4antc3E9wzpuj5GEqt4LteLLoXQEkNddw+VGEh8wWm52kOLLNtpCLSt0ag7+LqjIAX7OqkLfcSEavhdKTR4Vrr3hmRT+CxL9cXo7B9MHx9Ps5C"
    b"kMELUz6WSAYpbbdOcjCCVTdu91a4Q4S/ljNCxhdMmNk9IqNX1ySGXwa+35d8uQHbQM5nihqK4vB8TrCwz+DVUv5yEOtgjlsxkfObfA0cb5gsmYI3"
    b"9ARm8zO7aXs8FCqH+0lakkTJl82RofPAwBmv86XjQ3nfzwO0VhLapXu8184vzphnjPK3opeSXC+GNTcsscJ2HgRtL0kaRu6895FX5Ny5XThKdW3b"
    b"YYGwLJbW0aRi/OdT33aQirV+YEftdFIBFWi11VnCA4tfBwBUqwj/prbDF/C6G8rurmh0Etf2d2/yesOOw/BsoBvN7cXrRAdREXHq01VdEFk5auak"
    b"RD4f1Hyp8jcscRwt+hfeC4YLwsNYPYGOG/5JdhYqmU3j5Ui8O67lzQZLh70CV5nfpP5hweZoJgFuU8K8xHZmo24n+wYMX4zeh2IkfwhzCc/OxfGt"
    b"prUY0dd52pznn4yqDkPtsDpxpC0znnRop4/6+/atKoKZVdCqhgScdOyNK2XpWjaR62pIiQG7Y9KbCSGPJ1UwtyneZ4eem6XMFg6tkOzZu9ca87GJ"
    b"tHQ7BswiYAsyZxXYIqIUlI+YaVed+dulr5jS/evKwD1P7jh8wqu+RaC0WJ6Ac4XWQszGUKupQOBi8kCmebTQp3D9FOGzi/anjqTlNSsyZaSLkqLv"
    b"dgaqEQwS+mFOwWGKxo5yShkdAwifVZT0bEHL7+R0iyFsKtY9TE/6T4hPQvK0T2XiK8TU5Qy5iLSaHy1Rrc4UhmMuPEUxwMXXAXfsy7CPgM9vcz8j"
    b"9g9F57HoEBAF0A+y0NsS0XsvO70TXXz98/aRYG45J8NMqvmFA8JKecX0s75VIcyzfdeflqnQ74gBt4C5Jf3tz/OT4lRV5+bsmA1uMK4jpEh3MGbw"
    b"/HwJTVG6y/uG5B/i8zlwPxLBn+xVXTK1kJNl+Yl80EBXoJLg821roCIHvbUl6F1eVHDav7dmaTmMEK9ZbeB+UanO8MoEEFBUWlYzPn2Fq0xVyyC3"
    b"oFrpIIzvICOHri9msuGBDs2gz2xiDEk8mEGofaXx6bSogOErfkFq3LN0r1z/yxVQRciM0IIEaIi8uIh+nG1tHWsZB5QFjO08k+h3y4WTkp1X7lEA"
    b"bKJnsu1wIBU5lEdD7qV2sZBtjzMrjic/ZdPCTD8GJCHW8HhHs4rXvOfuGppz/1guvS99k57Xz5bBL3C5D7B/VWyV3iAuJYnU0mc9VzSn40cc/SQv"
    b"vcghJuCqUls4N00U+M9zQZxpWZXk6xRAQ+Z36MsmiPY4KfbW5sptxySNhqZsqgA0tbCFAPbG140LAyG8w+buLgI3JsGOBtTdR2kKfsEfZ791smIZ"
    b"iEjgQn0lEt9ym7H0s7hmoat9/uLmWgBDDM6CIyiUoqYbSTRiJYSk6PdNw8J4cxtmxslZc2hXlRgVjyeKeWt5GvQzovuVzN4wJpEkxV9kwPhvDMQb"
    b"rKy7KTaf0Kc1iZHarxvBQISymA4DYXDdFgQPIxRYVXMwGye6ThZZ6wK09IkQJz4zcmCG7dvbwkviYDRiwJ8pFvriQh8KXtJmH9KQfiLbHyd/aN6L"
    b"ydSyeVhzG+x0+Byu9+WsgV5CLgd/zsU7aM1DHlqLY127kzoABC/9TxBR8uzpgeBXkxCRYYgkHRj740L/Jul3fD8WKEpFAsr8B4pZv8+onzVaiHKX"
    b"RADuh7KIXefu/xsNhFnH8i04pNMdc/RDaZ73421JNdjF2U/PCwLrUvclFVnNgT510vbMW5idn+/T1XkGl2GOLzzuAJd6urCnpv8ZZimUSoJJ1isp"
    b"Q6OkReKj2wKosCr61SrngdIAxcTghLnGPVO8l4jJZFIBtKgKTirVjLWLrKcZuqYkE4ZL39T4TQdR7pXhmeQDE0ngy8G1zvHKOElZacj8vgnmiymO"
    b"k65UYrfYBnV5i36pc67TtN1hyWw65Qs8t6Zq6cV97OD/mYldrx1Cj52qnnR0dRcb6iK8v0IhpfSsBvmETz5XUyf8YoYEeMDIqbh9IS/YDPRkdT4O"
    b"tvY1clFvGjS84wQsE0oU3eQhXKy6MQu+dTehl2DRTM5wEcetRCTDxMICweARZNu6WEGz/EHOJ4tMTRjFbl7UnuMueNdMX2t5wP3042D43l5PP5ml"
    b"3iTh5/HsDQww91NB7eA77LVrwWKmBa5WcqwliI7NwVsdAZ5yyQaoiLLvfLI36VJdcI5xM69uOVnaK7yU3p5XnFIYxVo3kXRK/wl602GMD+lf+yq2"
    b"uhZtcvqxXbzOkLU+qEuYAIz8v57y6aLZe70WbvvfJ7zJ3ZYfez7rSg/F26mSvCMw/KoBaFJbddO1357c72h8InQo21dpfzbGbnNDJmWbFZIPhTAH"
    b"A3DLuVXTwNw3iY1NbHagRmD4MOVeVnk3JYKggCfCrKxBPAsv/tAiwk0zpYodl0K2WZJ0GEKeEjNOx4ZYy6058/HCTcKUgZaPO0G+9hz2eOw4Xt1f"
    b"9gV/UuaG5MGEV6JqQINy5NIYHoqHkjf6P0fgHnp8YBpN6s0v+ahSGQlKdIyAM3Bbvybcm/BetoyEvzRggMGgNHwEzrD9BnNKDnovrOSV+gCuWpwy"
    b"wjCJXzSafZod/aD9aCnsP3HraU4SoGFFFfpEjm2Bz5/S6KXTsaOHjNnqd1evovTFXtUVMXEGP/IJrOr1Dpy6aJyncgffxlv7F1vXS+35Ip1dgJSf"
    b"PO33ntoJCm3n0RxROpfoVJy8hNgHkDAL7GVTHDZxBppQwgbfktTr2wfgG88XA+oC1Y1QpjrfpVqBVa1CvTvlV+yR2ecsNuLoRkCPiVJariqqqBLc"
    b"cLAKtbJcyYJSkS+Fo33k78YvcdyiR6OA8uodkYSDyCxamoLNbvehu5ipyG1rbu9dPufjg0CJ20rs+mUTE2twdkucWBiCQq2VkEaReXY08iJHMv6Q"
    b"xPP7X/XiV4GjJQ5OLO++2FqVXATlMTZoWKvpKYmfARq/LQYFxSvZB4XwIMEWFRGj4IQ6hm1vcyufgjnJJJHKsPUS7ZMKRjKkZS+0DS+SjnCgNs7l"
    b"G+YFYzy4k0bTI/rd6zUcvQzelaw6zsyZRP1YBLIknogWfXrlCzTIwc2pYMyi8wxYrF0ocV4ijKbC6qhtsRSNizbibiWm6/x/f4p2qKQu+6kwyCNc"
    b"kshuoiz6CgjYvHmRsdCDZqjSB6b4iBaULP5KcxBC7Uz4nby2iTw5AJ5DUypzl63avjLzHN9LqcoFvAX1LPl8LJ2jkPXJHpM1pMhIyp4mnD3BhdVE"
    b"emMVEFtEHCtR6B7Mvwa8H0cOE+EO/DowJCW1HuVmU9gYF04/fGOWFr56iN8hqCrY94VHQKZ+u/2DHGEaw3DeCngud+WHWDxKz5uTbinkrna6fYbj"
    b"rWLYMhHfGh6adZhCbi9cAtFWs1xAuLaChriOJUQW7JMH42OmGtDRCzFwWaAG7wfvYgVM2OPBuTOx28BXc2IPwPUC3Bkt7ruJ+RZVWXzvA0+g+rP3"
    b"T/YFn3WtOwGIeO8g1ahoB7QcnIdodmUExjLOxtGCEABGkZXshhBRUetTpaZiY2N3EqaAQT1ZIFkG1+c4AMmJb+BW/n7blKbp4a2wifE0oWC41w4m"
    b"7ZODN9EGquYQDj2TEprhkRM4Cj8DasoUKU0cnWbwWIUkHTfVZolE03BB2tSwVdv2PM+M6sdybicqE0FKAWL3/85p1+/sHpw+3IMEjSE62AfMy0B6"
    b"GUZkZJySZczljQaS/VnbSv34dYzHPaLZOS3Tbc7dfH4wb6e/zrY73+6/1/zrMcAtFL5PNyc3dD//EHr97QuYlDe6j5Gg4Byr7Os3DB7Of64gRxJ8"
    b"2g5fSeje9knLRC0r3cGFTLeIsz2QGyW6u+LtAzKGy1xzc6h1fDQYZn0ZmPrwl6Ex2+WXdvKrr5CVN2m/tOvickwWrrXGVXAcvqQbxKag1YkeWDqg"
    b"hA/eSW3xaN/iYYMNvzRYzwm+HNLjhZaG0/xFDvisTfzddNw6gVoA7r8S0hzPtGsjUob/C85GCHqmtJdFVVG/WQoSERjaoFV4H+Hm+5CX29Z6f0ue"
    b"L5uua4llSo6rW0kWPhAr3q9lITgya3Fz31IlgIgjyaZoK3mz4oIYCtciQIt6zrJmq6fzEkBGMNX8ATjaIiNZrfn0YiXZZlhWZmrWWP0lXK36ZRR2"
    b"UTKJtlYzmG0VEoFGVt2GuDHr+N9ZVm7u3w+9MutsUBz8iL7vbr0OsDyQCdVYY0v52D0ngndKXUh/M46SKE0TNo/BrDTThw038ID01ltO/wYlodmr"
    b"z8vzMO+k8wLQ1YtlzPaPIqvWurojOvK/X6gYgC/TT0WssZcFmMQ35qayl+vzbyhtd/iTZW3yTXRIrNb/3Vhjs0yaNTS/MzQn1Iys1LPPvw3CZ+yN"
    b"G38RxnzY6XF/YKN9SMc848cJbw+MNTzZYa1lEuQdDBsuxz4bUaeusroCcgBdCuP2lIRMIzKjxfdqVpwRppNzOB6rgMv/X/aOoNl5pZ/nupiD1s8P"
    b"reyJWlme+juMzg6L+rPfqklZTVzSC1j68bb9723dQS3ifUC0BA6oTT/GY7sGPRSD8+XKPAK9nlHa4Pk6S9KslO2C+V2oMzrh38dCNar54ZYgRXIm"
    b"l7+zgS9LLNcKDupg76z1NR8YS9a0xleOZW+6RViLM4x+/c2MJJ1k5gFBLBBBjUQ0URYxP6oPF5LpsoeJxBUBnNorB8hM2mXcDpmmsc7wqAVhidQ2"
    b"k4iFj+C8Vb3jULDRD1RmewrHMgXqocvoQ4n7/vWbt5XnPPtUDoWoaXlAWgutVFx9TlQayZqpGmfinlEHIwUbSJjXSYgUBrnejkj61cGV8gWji8l4"
    b"iFltNlUxtJstFzv0S1em12z8SZ3Y8dtRoi4VjN8x/xB5DuqiGiDVbK3+lyq5pqpLXS0ueqzNXJM+Yhnp+RMSDNpSo2Io6f6qxhC2zqfFteTuKSgt"
    b"tKWtss0aTpU8B6xvxiL8icu6olwugfGO1kVos7A/HO0GTa7uYjbud/McYnQEECTRMp+JIZkBLDuUfHleKhXjcaNtNEi+aVcFkeD9aQoAx4knvnNE"
    b"h3fyuiFfHEV+X7QA6VzSOHffCtlyZHn0sOikHJCg4vPuKb5g4pNK+rM2SMkyYrwwmImnmfbVHoHuj1V5kW1UTFg9IKUmFaltVUPGwLceoAqi/Wmc"
    b"voKJSVXnhG4JabVjGR6mC0FHIKpFKPftVdfStRnasnE3lif4HYI1lBWI2krJZHd7Ng8pSX3o4r2Y59Uib5gpCAOb3KWupil+01LaMiYAzZsynFWN"
    b"BFtmP4zt1JcoNluADyF68G4tvAfExvVt+MAHPWHfpYmLQ8qHNuw2F4H6bLpb0Woynz33rXbYDgSdTyFyx+c9QiN34WKHi44JpETh+6DpyvHshKLn"
    b"2dPkz+l/F20ZQpVBkm+Tjs/de1rtCQuq7aJWU1l2A8uaaucdGeo3sdntlGafVA/OQQ9HjG9+F0Gf+93llyP2/GVkmH+HtiCbbvvULpjg34g6cI+n"
    b"vepkSHOrhMsJGLA/+68Ptt1FTuhJTicJVjS7AZwpWAzYhK11nnH+ccWT9a6eU3Lgtk26A9zHMij/MPBClqkPs8WKqeT+aLq21vuXx7LfQlV3BJ5X"
    b"YE4YGMXNWoR/X0mhbpfYAvBy+xdjKG8SLJDD5HlbhaCoo9IIFlrjtQA2LIT6sJCtNxnrSZoTiOOorbwHJnfFKJW06fn6BlEibB/Vc49m22J0P9Wr"
    b"M79cvCFDE78sI3MykmSbc8A61qBaj6OmIXCLB+48NsZK7q43w3JLIefFhjYfQXJr73rceY1Ojny0AwEtlkAvnQ9bOXgBHMjoz/q8TdP+wqEBr9Bv"
    b"nLERsPImlzK+vIGBUrGGG9sFBeKvZXvrY1onCYi/kcW0gudbhNeIbPltrcpUjlL3nNtW8ySQc0s1575j49aNP73GqaCaU6c56rkQupkxhxERv2zz"
    b"41KWacpuNpi7flvZU9O0hfOHHdhwurqbFhXfroS7j9KGBy9E7SSjrKorgd3GpaOcpmVYNccmhHNJz52x72AqlMdbAxTMVMAziFM1RM8rAggMWk16"
    b"X193807zjNdy7pJsQEXYc9yRUkBpev3ty5wpz0ucCCIig2afIx6nwX0pbcE3fiE/Hoel7Jo1+9nl5X/2amfnGFy7oyq+euOWKscN2lnn8/k1654s"
    b"O9bV3GhcB3BYgszsHh23bWf49FASrScIkZx8ywl5EACI79NPpL5QG0RaVfZt98WceDwyfztVgu89n8ujf1rO9Ffj29n7iFwD39dCbodgW7Af7L5D"
    b"b5rr0kiLJpksP2Aye8w0GCnD/kYilXqr07dK7vWv28uUcFaHELPoeOcm7aUF+Imhi7zaNte6tywceCJrJ6QzGnI3Ml1ygDVgR0EmFhAg5leX0pjq"
    b"r7lnpaiIFiJCVlk0uSPAfaGXDV0frDw4lGYDDYRp4K55iXHKq+1cc6nZu/X4NRMNUrQq3lqRbdjjT35A+Mrw2suB7c3PeaoW4jGm0+v8o/Qo7lsZ"
    b"gR7l8vnG892cH6KbuOZr7uTX8pNaCxIuvkNrwyOQLSMDxecg0TBKGUcSzv5fe4oNKxsdY7ZDrvn1csqYkpBR7tO6rzSAfg1Y4RaNLDvNV6qDk4xh"
    b"l29zroAP61cHVOD9VsuMAFKMY8eu3kjggs1xWNhr0txCgqThAEp1jJHRBfSkjevBp+NbbdTPNwYMzO3wIwFSX4ifVtgc5BPXxlEGr+8wIa7bXAi6"
    b"QJ8xVBnTsUIE3S/33eQOQBbKBAMU9S2iAVlrB7J+3RTXenE1bhoumQAkvdgcDnGFCQKN+SwvIvAjWOIWrHLRCfNsJK/SWAF+Ez1KgoUgMS4DCW2S"
    b"hDYHiT1jX57GISe77/t3Y3djuX2xj4DbCO7fJ++GB8+eGMMPPWZctevfNoIwcosu1U5KCdX/cmlJrlc3Of22O2vYDaKll6wFTi8smGWUh1sV2nRE"
    b"kQ5czf7zScV0b623NPcti8Qr8z+SthhDFmdChm5WYp4t95w1n/oD1CD8doHtmBuCYt15g7Dog7aHYHj0haXgk0IA6QtT9JCPXPuAs+Vf1OhJjsna"
    b"okWzhD/Zl2xXMDgp0+GM1CViJM5D3ueJ9o43g4qv2fYaPLWBYhLzg7+D7xy8N/bplI84sMl8Mt8rBLQC0+GNtZFTPQqDvvF6Ar9fcMnzjMZtl0bV"
    b"VjgQvQXxUNvNCEq4OVsr106NqjupCPouhqDUJnmJQ1oyYgTwcphC0Spwty1IySOTi+QM8K+OIhVJtEgR/Z4HE17ek0MNXnYgLsZNm9nm6jnNZedJ"
    b"7mdjiYm0IXJzvxJ+eC2EWamaHaAXzWKoaj2AYHIvBCimGy2C4kY9XKKChm8fAgAuBARWfCHRMl9mTfOf4hJ+Km4eU5qxZMC1DE/ioxvp9cxSse10"
    b"aG8a5JHXOGL3d+ozk5zZXZu1u3U52Ui1ePlm5itbqKOvXt/u7uj2o77G6HQUNd76ut0eyBM+u2oqrRM1hnFoEdyc5FXhiJOdxxdF5WvgF4MaXg75"
    b"Wk44JqJ/0890Pp5QpYkt66/Gz5buvG0mTMKjgDP4x/Mrq4q06WMSh3pufn708C1Fr6RJxrjnJcksfbgP9N3zkZ+7FcgwrnbMIzKrwzeL9FXxcpmR"
    b"odVLK974Rljyw5YVvkWAlc8hYxQM/W5edBJPiYA3WDaqwUwVNczyWk1rzXRfO2AtqfiucPVa+zLLH8LuYZHNfOeZCCRVDrEa1cqsDSLRDfnXawqJ"
    b"hkCDCJPVbguW92LDWKZSAemEdFOpiQAoJ5oOBepihFPh+V3a2HkvIzMsLEVdy8aHW3nkc0eObhDcnnWB5VflENQvgsnEp7JxpHkOKqM7GbDUhzCP"
    b"2wev2FTRrOH1mJUq2qQmgClvf8PQo0XTwcmPtwDEKBqq31oFain/WaDAQAwEOXpGkIVrM9BpEmdoydpsLMxp7x8XGlEdNr4pU/g2gVmozTYwSD2j"
    b"9KhDoJH6q+H7DD62xxH8EoHYcRGs0JYHXU5aWR8uxN7mF2zolXJGC1nfMsQ6LnKVofa/5NqhGfMWUNGWDytxF4eAYKTAe+mbofCgPW32PVYFfU4D"
    b"BTVSOCZOZ465ZbX44rJxikRoDN6SPaERPRWRgyge9AZyKk6FHBbUBzhTSwBpW83NypCUEVJIRZKAY1CzBzqFaUEbpERe7V4X7auXDxVFUmZfP5vV"
    b"3wREd34Wb+F/SdlZ+7WirQGqAZ3tBUyQ0pUqK31glYxJxwCN0kozI5k/Zvy2Dn45VaPui6YeATTbhCjYRKEgz00S6wCwN3dNCLb2gq/Qv5hgELsV"
    b"MIzPgNrTCdbO1qfSeyRROW7mreW3E74KXKKq48r4mmEwbSAzEh7asEZoC4wixWg1/T3dlv9tUNN1frKHg0TsYcHSA3ivVtB8Qb42Nz1cviAjP7n4"
    b"VUJXs1q5x5GkarN+izX77IxZadclH6PIqqSvteDx9ye23zPSuK/C6mmHuGgXfr/vlSr97BEbXWsECf6mteqE4CvLlvTzO5Wf54OgPpjJCVfSSMxL"
    b"vazIeW3ZKmNigkuX4SGUfKTTFr6OwnO1ef7M7ZNT61clTZdff7/frMjle9aUIwXpTAamNpAPMkG63tZdb8It01+4EIgz6KZx+BvBnt6F6TdMbjjZ"
    b"qcPZonJz0gOzFpr6cA1Xi+yiKokPvkJycyRukq+da8d5AaNzwCuZu6VZHxVsMuRMD3HD5YIY5A6ChOfcr9rhFgAXn2vT1L19HiM9hmZtOjGWPyB+"
    b"DS/8LQI2YZ59UCDhkmlv+eLvHKOKBtRpVkIREdk5ZSD4Obf4vR2Kh+6z2DR2xcpCIp6Algeu63LAyCdOHoMeenJzOMLdLAajm89px1N6gzH5AKva"
    b"YUI2MQJ1zOpUoieE2tUBiBDPF0FqZNWM8uOlagQPTPW2k7zmE8TXpzbwZujwL9yq1FwkSkfq1m+lFuFj1P+5nVp6B2IYjLliDd1LKlLtzVuhf8SC"
    b"X8SQgO29+1bujPwiweydq9oNXpTjq5h23Xdh+pPl2WC6OkpkMZFOlhCRAWD4wjD61YJbsvuZPugsr6IjE/lOieUHfmbwLgzWOcMBu0PfKKHKIF14"
    b"/46MiKOI9jlLjDeDYbSKx/71Hgz7LkWnMsxSSRS+CZB/GLZqc/09L8OmHdS9iRiWG/5ll6St+ubLbebu2jufUJbVHmKsfIOOBAKQ18/axdta92ka"
    b"6syqsd0hE4qcS+NJHuKB5AUUMV29oe7ttbYry3nYVi1KB49CO/RGXRLCcDMUf42KYJjDZEwVeBUtTdLMAmBf/qB1o7Qb+QUUW48RM8ysiqV/JE6x"
    b"IzXnMqygcXMjPWt2F/q6lSMwb1mc89ujUHyNEnnJM31JNNGH4ejXLaX1uhd8iiJBITtmJb+RQUHp9+0ekvgcMXtFeaRKqzSVxzDEwPNNoaE3qzVT"
    b"fgKLOTpDuj7q6eZn1cxLBIU4Egnk/0nsGCoUQOOKpy+jsVoRh7o84U12SsvKef1RhJN/wZDr71DRaUHuo+LgUvjrXlHUYCe3sIg+hKNciFcze9up"
    b"IIrh62wtgmhu/LZtlmA1cNy+Ah9BgHtQM4/wYTNlRgXcnEopi87Nhl7K2G93d8mvo0lhSgZe0PM/5ER2ZHr7/35F4PMr1Orek375zkiddcqXkFn4"
    b"lufqV3cEb5KT1iM8mGr3TE01Yu5I/8nx9PNI5sF/gsKeJ4QH5psJ6EHiPNFWdexjwuX4wCX1vQmbSToeCZh6EzoQLgxYRp+0a38fs5rbSPvFpkPJ"
    b"Yx1OO3+a/TNh6veIg3x3rShsJpvNj5Lg7kK48OEsBv+Wha7eLTasQxkfWXH0LJ4hvzrhxmUXH1ydcK4FyO8R9ZIj9chDC1+y3/NUPpmIbrcUWYhE"
    b"icHt+BMIGQLEf7PLuF6CyJaSOeNSTEPDsv19wOLjMbqwPK1tPiI5ryPPG25lN/ZPdOwZlEiQKN1ZCr/cCn8d0r0Fx6x0lgu9Ov5u3Kt7i7ojuOaN"
    b"U/H9ilhucpPrYflbucOD6LuAM0EwiNnTS4KHvzilNDUrF3q4Np5CGqPi3Af91yuellAz9j9TXix0N8uXy/s+AZscK4P1Mw8TY3/wkz9b4gvrVsZN"
    b"OINqv61kMzu4WNqf2J2wTGp5M36N8XpXTOfjCYjQIU4BccgSv4dMcdDGPEhmkiWoDr3+T4CSrNp9ICmFOfA00/HF/RFGWIjViGMhvj0MeWb460sq"
    b"RCMPwzh6nozENwcq+IE6P73MQvorvRNn+fmIwAHg8bPx4/OhPumwKLE2xr0YOv7qsd8P5wchchNHYKDPc0SXBmYuhkSXucBC3pSk9f+I/7w9ciSY"
    b"ZXlFKgVp9m/BEnuCnWwdfs+PvGau6IWvt6HOSPO+Eo/Vbe18LsBUlzdhkkCy9kAMng4psnmZi29CWeyUxgm0kyl1Nt4NIh0+gksi9yr9K3rhprIY"
    b"4nj917cR/Pv8TokNLXvjFLIA/cAUHmF6RTcsNqvDUEK/tgg93PtAQCbJZ/K+4ivJad9fSb5JAHmpYiVq/egOKDenNlR0glxqyWXTqv1u1lgx1tMI"
    b"SeTgRcj56IkjKCuh41VFmZYrpE4puPOjNbjbqu3Mc1Ns8O4LHt88w9lJ0Ycq3IoSTnEnyjF1vPnnhUNIRCeOOjCdgbsyjBs/1Rtedi2uFNUZ2IXW"
    b"ulW8rLlsnRbcXyADXlJJ6ObYgAR5zRe59YEDXG/AxBAU8NcDMPAPQhhC7I+wu+C0ZXVZPyer9hK+fz9dLntXIQsmVvDtUrUvcZTT8aufIikqXlkW"
    b"agtcPfu00JonTZ37zZhtXeV0VkJMiVHu19TAyBmjc7HGYwpD1BpzLGBE+28RGzuejWNQjMzZN0sNETdFVSITUg9a+6V8m+b8cUJL36qITd583Dmb"
    b"UJ+fbhotSRLb4i7jIenf6kvU/fkSO7Q0/tipYv+oGADJrJHTxJ3S3IqWHezlxhx1yNR5biWcD+LwCROEM2Ih9acRWbHtMA/6hIenJk5ykcRporau"
    b"JUyNU3z3c4ErZyVmdC2ZCg3YSNFbRaWUA6rKdsclS6Xe9j7qr/UJy2CS4PvGQ1xjfj8AwmtxQv1ZKrqMGUT23GkOyPFMH8rgbDzBNp7F8qdSp2Y8"
    b"FKD8sZ8YMy2mG46CZQHh7AYlVEl4Zk8XMqSNAMc55fGcvvWEJcseOEfV968vuaVy3MRV4P3M9vbRGO1tZlTMyURytOmxUDHKbKJ+nw+WdhDw4+Ds"
    b"Jf5630SuMg4JhEwLKdqkMbnuoGODxpbHOjZbI7nJQ1tGOc4VihLrqYyckgDPTn/OaNTnGdNTRin6SLuprrh7A4WVdgbC/rGDLFfnpCHwKB+LUF0V"
    b"pYi0mFS2LKjX3JnUWxI3V9LU/LTRH9B5cCx1dK2HZP2YRGpPO0V2ZByxCIkj2Ldj2UiEmTnjpQ/x3I1fNqcRpZmG+9vXbBaWMfo5kN580kamza4r"
    b"revn4/bgwSjeVb5CfYeQM2v/fxqMKZpuPnH7jxMjKN2dsWfO7DvSn7wqq5q5qw9rru0vwrBa6nJtcwcO/fJor7Tw9SOCNJXATIcY9Fr1cLumfMmr"
    b"twa3ehDzU4NPV7Ufuq7vEFgc4H5Y6X4sKWUQHUtzoYIMmaOnIqYvz2xW9Wgomud6k9kMOHDKeaEOu2BTMg94z9CnRCuyWyw8vN1qoTZqzV78lLqq"
    b"fhAWzIvXfS4p1GjvVk5X8AIhFz7AU0QEqZ8qLdVgJaz2J1Hub0hgh0ZlRWxCzMjvgN52xA9RrnAFQK1e7sGeG8EXgwO4gvzMY0nnGgKx4ze+3i50"
    b"sb/Dfhk+pqRybvhod4YNxehya8aG5ZuBvrM5Y9/uQVq1L7JKpXZKEvbJDjWyR4CfGKSw+wgLpfN7zgVvTaBeBvLvoxLPcExVceb1HKB+X+N6x1T2"
    b"Vq1B4ptiMGiCvjF+SFaR7F0XCPZnn34XlrdQab+RXDcVC6DEt/IUJ+hEKi4+hOMjrKVuuoU18/3aPhuzNyTd9hFQzPFoC7BPr0h7P+3tAECTbmkA"
    b"j5a9P+lRfqyQgEmdtd4Ews6CDAHw571+usvX0/9UIqDMlo1BDovrz3fuuv232hStkO6cLUcPEbiAcy20C2aNtCv206ct9y5qHQLzClAWgvrdcWvI"
    b"Ek0jXU8O484Y1pqqlAObD4x70zSJKuVfsBbx81jkt3wxMr5EFS9oyQseK+oA101Qksg35S7X6Rz8sX8kMJgpHLhbK6fzOA2tSGaqIA1ZamUXiCRE"
    b"nV4iF9qHNZRIg8+7NZ+0QTITW+ZcXrVGfLjFM5/kyQY/9PSeajx2MU/yvRvRwVQyX1hSdm/F3qzApwxvtdoUaOjjdHJhRQDl131dja0GX1vjZEdS"
    b"pp/1EeCaLx6VVijfbKbpA08cno5bQgH7zsEbYYutlL4dTHeMUgcFsk+3rHMN4mXCqWVLIC5XGNaoSCgd16BX8EHWoeb71VlkYrHb42cUwucIcmG2"
    b"Ah5Ifll5u2Q0dm7Mq3gI7BuDnjaRPgOKLtFUGUGPwntrxHc7AsQA5ZFXKKsQPrLY89x6/va6kzSTe7y2aVwjy34p3kqassDobi8FRiTYD8pUItRR"
    b"YO9DHFVYxSLZSchMDsgl6eS1dqr3UwGLzgdcOube0M+zWgajGtLVcxfqsY+yBJF7RnVKRFTwmXhSqq6E16nvsTDaht2finpmEdSVLKo/Pe7y+kQb"
    b"Km7chyHAsyb13DLR36gFsSG+EWdw0WSjSRH1Fsq/01mHPmdhpgXOZw8Nv18aCAIIYGr3JZUlBDIqJGehLeb2rapGwNjJryxd/ids0fIL3VIScOM7"
    b"9Y+LbcbrTGTeiE2JE+hTweT/PPvSWAld+y3hp74etVy5Sl77ZWSBACWrJSe/T/u8aWUD+na13+jAdBN8SeMYoOy/80lq8YsQVEfzq3YAXuEb0rP5"
    b"I/tlU3ThrDFSR3dMXg/u1REQmateHIR8tXnVPczjhdDfeP8erSeozDO2u0gRDYZb8lXUKBaeWAaZV4sflS8UUd2cni5iwYl7IzkJpBMey/g2sLb5"
    b"y1E/t78uRRaGm4p67enK9DNBv5YsO/bSxNzRZJFCKRn72B90TO+MDH+ESGUgpNUsuewxZUiKr677lJsqgJ5D7UKeWa9ntMGR/bzYdjUwySN/sn5P"
    b"R7+LOjPTrmPhwH7jZSfupYRk4xdV207ovF3f4b6NFbAGjBiVP6eMaKZ0krg/Z/V0pkcfLoPKmyIBrRal8vkhSTMWrN3gVSxaTWbsxhlv/sQsv+ss"
    b"WdKZIdXOJd5TE7m5xj1OvQVbuGn74Tt+MPzCtb7UZwLddvLmJyqTtOcn3v6MHgfljjtMX1c7h7whYOrhul9e0epz6u25YhKXRKs7SA6qM51YNdmv"
    b"5a+WYehDAgbv/VbtQpMoYMjgLS7VozN3G2CvWH6orAFtXmGt6+UYgMAukQxH0t2wxeZyW19d0xFmQ/RoeE/2vuGcBmToHmHih9V8Fz9MPJsT+0wu"
    b"Hp5+2AxBNHB/9+j5NhN4LuChrtpcN4kDJAqIfiqgq5iB0Ci9o2WQITHjqN8Ss5adn0KvncYYKlAQKIJGea+eVa3NzoXab9hcwaC9/7kYQ7GrNudw"
    b"C+OBhS9aq0tjUZxkMktQGjKoSZVcX15qNyrs2k+IlMLRX+WbER6Vgg95Pmdjmizw5p5PGz1wH3il3awmMQqHl5FE30Tia3wy1FBsS6uRQu/BlF5C"
    b"eWpkO7cnI5B/+d7hghnRAHLJjhMzce9Dg7eD82CPkfPEhiQlVCVWxYM2T2dOS9P/nzMYTJ9R6ogAKIoHo9VPmkemSkPrD6Sn5u2M3aePwKBS09Ux"
    b"+TMjgKJWUHG+Lwt+pMQm1rh4DQbH8JrkZM4Cb4QfreuZtHnlnZnVFd/pfJoNc+N1C2EQouDYREgpTusI6BH8KoqlhOmlWmeLMwwJsDUvQzi0sfFH"
    b"bjQYcviroNfrwuOozCDBeauLjRNb5XIMKeHMVK2OpmRZDPrkTyI1CMtO2q5X3cwPXwL0Is10Uc72VodJQ+HBTeirS0toiVdc0umyJ5LCgGVGhA3L"
    b"cFY4v02zwsUBeUdca92J179XoLj9efmoCEPgg/kp+UTQnvCoQ+9Uv1T/+TqtW1O2A+/uABgnbCs3s7Ow6tZeOdZ9ZnDp9NPSHyaxrD79r9xjz0S2"
    b"7tBe6n48nViiAbepILX3vzR2meVwrVSlwsrKBnN149eyvIgXjYCuu0amCeC6yzCfnYQcwC0cJyQ6jMVVp5H/N98Ca6qZhSo4jRN5tKzlho+E/lxw"
    b"MQYY/328ph0EejziaOsaqt7K7hhi/jcv+QEaHAJ0J49dO82Nzjk8CBr8nIAWng+roTnQMtTbdWxSpqTuUx1fKIdQ1IiVMgxvcI3Eh0m2Ee9zjbN4"
    b"LNdTl7WwVXzpvg2JwzGcRRQRwVPdKfHfVkFOSko8GtFi3zFhhjpCSH0xXUPGxcscLMURpZlYZxtZjtuzjrSmMDFVSwRIARL8bAznImbYRNOTPtVJ"
    b"RmKSJFRC5zwTFAy6iDM44hlRzqn33vtrPD9co+SEI30CHIjXOzMBlB0LXBX1KL8Wbmxtildkghiqc1nVQ8p0DJmbqxyrJzNimava5JbDn6761AmU"
    b"RPbVZe4nlA0podWCbooKtzptgOuH3rR+3Y6m5nGFi4JCiaL52Mn7ztaUVgmBfU8ktnUKSL636y4g/LaNc1/RPC0VGRYFKbpQEkBle0ZRcqWOud4b"
    b"ablxOmsH6C3PsgktcjG+xCd5RJRUHrkTLhOzqtKY8rc4i+9Vz5b4uxAvJS3iKGaitT5HbV8/oPqEmGY6hASUoISPbIWcwvdMMLEfNKdE99o6Lxuu"
    b"FG9wKCAjjyUxQFjWTWn/WtuTVZzz4TeU9dHtrHJPgQpngcORV9LvpmGiH6eIFL/1hY26u4baLk7BU3FSHRZM/Mxr+5tOTZUGHCm1v/c8+98kVftL"
    b"yc5JFkKrjW8xHU142idRPi+J/iFOtnGt5WHA6kzN4HFYgCAhreM40vDCh8GWzIzQvuVklgALMiPEpvXz7kAY1ASGp0P13oenLEzMCyoS5pVAklR2"
    b"f4izOBkHEj82Cd+ZlSM1IiwgesYib/OCNLcc9eQ5t1siXw6dTP24VJXmRksNs0qukwP97DW67iW1jP4r0eJEQkW/D6MP6hqN9LZNgMmDIxs1Fvzd"
    b"cyQ3lOvK5Xz8DB6yFP+TjdvaZSC9pzjLkHQzLi0pns6rv7PfndthhG7zGfa8LqXz823MsuAvdJVUHJqmKFMPZBRWfeyGD8JBOwJASFInIDON6PPG"
    b"3meVMv9VdQbLef228iKqr+a4ThWKmwenKZYx4RzKQt4ZY94ShvBay991BrnNluFUx8j2tQU2oqR4yP2Zcl4VC5qgye5WKcruf49vPmdFd7shXspk"
    b"QRw90Iz0acEYGdNFEGUrllheUgJZvU5MKV4VhnFE7tVxdfnQykkhcVYCN1LhxlxgclEepVfhbSRhE4NvzinRoWcptaa+QslM8zkJNHqbsi93Fpo1"
    b"DpUyrOe+3HWVk45TGQvJISX1DiSmbM2K58eHYGAR1lixnw/3C21j2v1Oq+hr9WJW3De46c+paRBvuC9nHOU39rTqqldlHDcyLrgySgCI+vpqeY3p"
    b"2/poZDduf0uHRvIVIvreOhaWajDpUv9ZHF4+pPwzWJpQbkRzUyIHyhEF3pGl9xmCG7vYrqOGrQMLRJjgQb8g1sg7+cw49dwq+U2Ia4qo6X9/I+VE"
    b"evdZi0cZ9RLnY0iex6LPuCf/yGAiKI/qDt3jIyHyWVbuYE05yqxKNDqDzNsHujDBQNouSSFlrJSzW7dmF5TvUXw3H4VMmA0BvlVwulpmTpdpUQTh"
    b"Qf0Xstp7S9X0fJ/O4r+qg7HWj+n55KN1yqR6BSnSOINo/sVPBFZmXnHy5w9LEEF4fT4xCTdC3YjNwDIY+HEh9sKUd61ekaeI6RAcDwb7wAk91v8T"
    b"AkKZr+5vMcI4/gm1Nk5Ll8fUW6SEOXjoYkUMN5Rs3/u+oWhqNzrbS/KwvMvD1F4oLo/awrr6bKxtthJUmOS+SYuhnwaJzDXowtNVay3vQCnGRWdN"
    b"gUVFi8/WfDrUNGPKtKRpIj0JvptLoFXFmnCa5df3epsIp5KFNpcHo3ulItSsc8qMQrv1eIK6cGV1lJowBLwlG6TrPM3VdZZg30H9s/u/WS/0tlli"
    b"tu8uszLanO+zHpOZtRG34ft7YabJS/+3ozbwolNTmrmwq5884qMDbu5EhR0mDX8EjIQyQVYuhWwxvgAuw1lnoM/WTKYCXK6p5/fMeueShtqwpiIS"
    b"C6g54OF7njAtpHxtB4zcKPSamS/n3pb59gcpj4XqF94cIOqXX0PQMhfAAhwbNpn8iOL100w7f38w4HY7cTTtIVVPhH1i8BeRZ+9oTAIBGOykimtu"
    b"CmsCvx99vIvc753pag/K8+Naxa81QcLP8Y1uDtiar+XxSt8h3VZ+/1/87nLC4O7ouhQwfDVfdjLu5kYgtm5O/Sm/pbVFsHMs1kVeppyD30c/Yyzd"
    b"hPRCUMl58jvvdO03f7GV9LBtc9Mxs30Sdfuo+Vgol68crhfBodgUwbjE/ZhI65vmpR1LiK1znbhn41FnsR6xMrDo6dZsVC+Gio5P0tvAPjpQKl7s"
    b"U9G2oy7O7V/6bSYKPohiAHrflPU9KRyGZK0ZB8w/RyUwIF4N8kuTXU039tgL7nWscCl9jUsi72EYCGfJ7Oaj4zWkQu1PeVDiKWWGR8kUMPjrYqst"
    b"yL0fyFCWcJuNnmHNkUeb91EAqlLxPSZVRpfusGKcKI1/Ysz3j30VWvZ7CYt1vAH6lldfzxXwRr9qBLou0mbPs22wm0sctQS08RiM/hLJMwd/A5T8"
    b"A5S3JIPTXZLxXHUuSLnz1afhvcUjd0vZG0G7yQGu7+aIjj+pBIPKxXlGai1UOKZU022vBdVn0rJNTa585opmm1M2IfwCJxHFc2v77QkiYcAw5Bq/"
    b"8zpzOwWICZdh0bUPEE1vbUut61VANokPQh4zwf/LIZfnf6KKsS8iQVNeBABlCCP/nJzN2+Z5WtLfsmdgffQxKDsmZK979iChCAoibg/yVawwUIyl"
    b"5ZnJXBEKancfnARLy8CndFPHYscVM+HFbBwoJpVZhT/FRcw+r/t8O1wF5325wHz0hOz7DchPQz819r0+HFAQpX4Qmjd69/H48wZRupzN+z5sLIOC"
    b"iqoi4KoFp16LL2affElSz4GbTwPcsfbZJiMYKv539Pwnoh3/TIbbDih5UuBrMRK5pj+e3H8RNv8mljU5b5D35LNOmcCCtFu60Xtla5wGPOelyZOL"
    b"8RVhaT6aha5CueS7AoVv/hzm+Z57aJ6Dn8lfl7r9kIWa80ArowYifPFaYRQ6KLa3k9CI0uzYS3n2D3PuXZ/3aRbdqLuOH5uKnH8N8GC/uhH3tCjh"
    b"eaX3ptYPPDsny7zXLyvwqQixHP37upmXrj9lod3FS9Kk/GwZ/1a/AVdGVLGKz0OJQHjCWH4M0I1nsp1XaTPQDGOODEuWj72nia9kGoEHCNWLQ4SO"
    b"ETTFQESMxfBbCqwJIqQEOI9ljZf3py/vr3LNUtiLVbbqCpc2GfZV+qwjIQxvtKj6QfeuaGytHWotaJ9nlUVwXKyTRTv6VQo5CVCHCL4QP/UwcPUN"
    b"G619ip0Lb8Yme2bR8eYYIDkZ8yNxfN+bU5hgVLWFTxxgV98113z8toqk4MOYQVSW5jg8Eur8tfQRUjSPQaC5cwonDV9zVMDRhh9/NNRXfpTyou7H"
    b"8NUz9odz1DzCximPBWOkQtLQhSeQuitlTm+h8aWEyc1R/9+CpSMcFT/Ti4VU0pxx7IJOoNK2Qqd2DrC8lF8oRae2Nxr4kE7GCDR5b8Ji6nNOhCXr"
    b"Ljlv4AUjRtlV4IptIeDmhwse2lNgoQI+R+6BIwUv5/lpqYymCyx/M9/DfLZJl25vIdJTjHzIQx4x8UpLONdGZzQEX+D6FQ9fKRvYkdHMQrGQ0sn/"
    b"vOLqDZFO+c8QEA901E/7x9d77UjIdGua53MVW/uoW/QW3v1bLQ3ek3h3hofE+4TW3PtQ3z/HkyVlUGRWZLEi1rvehyqC76Mai4bk8GPl0yKCp1dG"
    b"pQlp+nz0DwnG8Lk2RkqNUP4MbIa7rirNokzB+ycv97ZUvwBan95hgKjxK+KgTW8mjtBVteNX7R0MrJaLDg0ODZ+6zrZ7Xj+dBLZo7kkHY3q16aYh"
    b"SBY9EQMZ40MyXetpgwr4ZRDQyPSnF0Qtn+Jbj/tDHwdEX6i/CIRjrAueuQMP8kV0vx0P4itNGINpWBbxwbEF4vrlDQWO+4j9+6dIBSAfDJp2OaW7"
    b"uC8UgfxUmBXCc9PFEBjWHU2wNMZ8MagP84w4t0aFFAMNrfBG4fKpdu7oaqu2AcDnaAhEy/Hn6AtnIld6tavtOVToYVHtSPOQMeTagdvgn6zJ3Sxw"
    b"LVVPQeYrkzARJ7qc3s0xad9LJ0ViFR3NczRsoP8MRRoZr3p7DFGFyQLXU9i08ToIS7+490to1I2wiYVgar4MQFekH+SwL+r1n6MuokEiZnpi629S"
    b"ktbXrp1W1yWR2GH6ogT0RT3lW07EIOlJR/B+bpM+P9BfNMO+DGBrGZ+e0h1weiCo6gMvoThty08xRtn2wn1vaYTXjryQC0mGHtgtf3DYqNeH9LUt"
    b"GzU0hxe5cfCPkxbuO/NOAeeNsgQJUrRhsoTFMhSr7KwP1You5g5OdogH8JRLtmBOguApzXcE9uIYQCadBGrPOdtd6Ap0PcO7ReciVdUkZqWw+K4j"
    b"uN5C+LPfaI8mLTMpETQ0Bb9erRPRGzI/dDuPewNKWQOSvSNIw0GEsHj8eA5+3KifOe9xWSXXtoDmn+J70XYUHjb6RVzirr+hDdX9mDBwqd/9HW+T"
    b"3cKqLwDCb4o3JU4wXSkqL2nOL5CmsC1or3rQBmI/rhlW1I0XtPgGI1QDNJqeuQ1Ic0Lk8nZKhDZfA4dxe/zBsvzEwaRdDr4pCCdymHHD+rBQS5X/"
    b"et1QvJCj+QHaDHmfduY7GI5j6sdAgo/iC1dQ6yYol1TOcq+FoASGjM+kJO45xmFemYP1XIaN/byEvZr+bwe69hvE92zjyxf7DY6NJpvy6Hw6fD02"
    b"p4ZaGTGhgqIsyiRxvfpIkzHLzIYfaUx1+oP4aDFxquVcbcr07ICeN2sBNax4aX75emUVVJsB629dOuu5PwaXOc2aE/KQBwRyjGbYZVMu0/hpur8+"
    b"qCo5fH4XynBeJKncDd3sJ+JO7CVLVzollgR2s4arFn6iN78rarSlXncLWJwhlveuJQZcOC4E1R0r6ydNMcY3PYdly4V/Tfl1Kn7br3u1aN6Pmzni"
    b"l/6GHMu0XwhcHKfwVtNRc5l/Ynt7eBYWSs/T+5zO7txBDTYFfU8vdqNd+F1A8Wzzg+Mr9WuHPyiavw4FQ3XaYlxmfTa+q0BYKySzLa++5tbTxSvF"
    b"4L07sezcxIFaIFkBwb2b6lUxx6oAJPZU9wwx52NExGegBjxMeL3YfX6ea6AC9O/PrrXjDxMUKaWwq19TAaLlCEhZ9VfDdRijyEZOr7UhoX12VREi"
    b"fCB74PWfm1ZY0gOjkpTgKmVcNW6LA9kOYKYcMQ1z5RsJf+DVLR4j35aifJg4PaJc87F4BVr+LspwPh1GHLf8qwo4F9dfj0EpulYYIYUxoFfn/iu6"
    b"cAQ+cbZE7yRBwySJJohjLTIaqPX5da0NEYK9axoMHX6wjwaAvtA6lf3RfHeBplbNH8XSJF3odJq9mKLssI8J7oXvtJ1FzYXXTOkYimgY2uqgmxl4"
    b"Oj83gWb9dK9g+U5GmoT8MQoa+jjn8nOgVAiW9c/LFbcIYMAPI5RXXO7yOPaV60kd2YWfaZhkQb1uUL0v23Zf8pWGdzpv55zubMIVWjwgbvYQUUJT"
    b"tS8Z42+2CiGL3NZWFxkZZnt0atezhxQcnTMnTwGrTZDbFiZok2N89oZGhyajQzDo9b8BOJAyggAL0w3OKtkbsGkWH8oa5T4awYDfZPuQcZBrPewj"
    b"+sN58IetupspSDH3lxDoe/1laBiee1WZDslv8RVkv+KXdnTHQsFc1O4k0OK7PR+W+s4ZC53rPG6r0us8Raj3WPQqSaiOQBc8fuC4svbTrBuGO8o5"
    b"e3j2LBRQMPX36P0MujltkGSJVRnhphTWLjD1pS2+ltBLIjXJWuowwopgOQQM1MY01KeirKMNw+L3hV7yXEDIz3hbmLHMrXHudzJLRGasvVxutyxn"
    b"KgXjcrLnmkeWG/QJul3aJp3WKDbqV43V2kh0CJU4RXOQp8FrAVmzsfoSSepsuZVwMC/gmtwBd5AHcI1E/tNsWFzYC5hm0ZktN3EMiR+URHsAoljb"
    b"2eVzBhXE11BCVY56KSedHP17LcRMkiipKTTjO7sRiJeilIGTGZXu5my4MSQ9/i2WIgZdV+HlXpI6Q90fsvIemVHtFsuegu634QDvAt5Pd8NIrKIu"
    b"Gil+F60B4ubnWf4QHKJlEEaj/Egl4LqnlX+3W136fkm1chdenGs8I+U1ZrijXaUBhZGnWosh/FiHs6132N6ZKYIaHAAvSFIU/YXRBRjqkTMrZ3nl"
    b"5sEs8rwt6Be9oYeHPvDXDcuNKKBfLn9H2HZBGK+wFffAjwHkDzDSHgPcRtcrts6BPELZmHLh4oTqbYdrNqZPiPAjmMaQa7fNMdz2prmjWNtg2oQ7"
    b"60EkH/3F5fLihPmDNqpicK1hZXniIi0nMghk5iOBfwAiONVXTWGtVhxMwISMnjTNYs224Hyt3EYb4Og9/+UtuOOzbL9JUBUk2kEkCzBlT810CIA+"
    b"9TylOKwvNTFAOrZvXSioRvVEZnwVFQsXNfJUyH1OCWPhBH2nGHh0eJ9ln13JCtrBDYVqINIsGbwjTTrEtfdVsoO9A0HhL93I01ljZW4tODkovH/U"
    b"g0D2mKmIXpcfdMHxax+Qv9i6NHQ/b1PYAd0sXUZx+vyHilIPKahcYl+0aE/5AZYwmgfvIzAYfSqWLPUBVwvKr9kqazZMhiMJkHEdlKo3QTyFopeY"
    b"huOrGPpMBdlVGPPKPxJdUNunEwcTAdYqrNWWcPeDD5f5mlGs1DlPhxyJOs03f5oeAUjdBR59WGsjB6SnKhiQun9UBOBMG7Y/fDpfv9jsvsnYNJGO"
    b"8bZBrv1aNR8zLgL8O+nN4fJOS2L5Pe0kUMLIpUIXrJNRpPgfeLukncEMdUBFBwvTwyR6rbKm6iKyTPSl+BK20bTg4F7GbyMkbM+t4bm2OymTPhkX"
    b"UzNNxCmjn/m4ajo5kNh5vlyP9dcKY560e+1VeATVODwVVCl94hqaqutQWkH3D9Kb3xK63RzubL5OiV+UkG/SQ1E6Qu/a4Nk8Q+FqZj1RiQfJkOUs"
    b"44QTXr5Ka+qz71Ops/6EXLNSMhYpNGSUJ3kBuCG93t44axEJfp9eTxbe0goy/lfErcHTXycTrn2iWW0r/Y7jUhkCC7pUy6tLBE0IPvotpx6+RwrX"
    b"Rw747UkxfvWnZe1m2oeZw/HzIfxJYV86HEFjFiF4XjQNREhBpkDCZv2fwk34OdhZc3WuDeX8NaZqAgc630Zdh5M7gTwsGaoqOql+YqEyiAu9noxU"
    b"By0kSOq7xk5vFjD6AeXSqxBg400C+hDk2NsVRCjLxqR61/Uy3P5S4fP9nbuHy2tTdB8bTPMhbzIQ0P0wxD5DuAFcMlDGp8GKEwCqK7+MBQQRALwI"
    b"Z6GD6tQZXmQTWahe+ZzR+W5NWTwBvyJX5GYrBj3liEgRh/04NKaTUa3ibYnvGwSVqwUSX9osaQQgsNUmKfJvbS4gp4oPZb0zTOmqBrhKYui+dHkC"
    b"5xmozwI0EmftnyiQqdQDCr2qGwLPupzFufUgmBW6H/btsN+Rx6Hxh7ycT02tRHyOFd3+UPRcepnTPpopdMr3sYeKX1afdMFXPkqNfKDmTLS3MDxo"
    b"gSUg+AE1XF2tLPo2G+VU9razEAtW1e9Dcw2lBJq3hQ4cDGSnhsCzFc6HSZTQNNENqOaR1Kov6YryNJ3hl8jkHXeeAIQOGH57Aj6LEvrVL9cI4AUI"
    b"Ft8DGXQR8kuCq4142ocpQU+QwY0+XWMEx6OW4Vn67j5t1906cJ9mNi60D4pyKxrLlY8S9XQGvYzZkL+qoO+fGqYito76SJUoUMLx59GVj5r+wgPV"
    b"8kjre/FDQtCBTf1e90tiisgKsKUOtlj+05msPA8z627AZaLhS7UOUS4/WxMrYyKkd4ihLqWDX3eNrZfOLHPaTEMbc4nbud5tOlWvdHgkMR3VYiVZ"
    b"pcwbn0OGJGH7NNx2OOWr2vS2aJ8d9a/S2fHP+K01os6dFARMlLN56kjbKGrLWnkIZRPJ0gLgHnd+hrIpo/hTW192OSzcCbb+1hCa/8BV50p85Zkj"
    b"IbJk/IIG/OERAbA/NxAPg0aXIHrwkd1/WhXSm4KG8qAKCuftuMolGv6Vp76OA2tRKpWax7Oy/VtX1ao4HzKst/v1ZG0Es4q751n2e6Y2mdmZyDdg"
    b"q4ZJtRLLU2nlu5DbW9HHyzESD9W/uyZ9Xw+Sib51w31sez3KUppuNe2yCRYCbxJU+L0WO5WYwmdqCMQ8V0a5zOVDIBwIaowepsM7Ax6YLbwi3rdf"
    b"JAMZakIFH3jDcwDt1wKj4lZwjJHy7ctabCLq968Fy+LEc+RLXL/x+lGJT1X8Z/ryUSl8+w0gFq1g60uHWEWzrF0Lfr42eZeu9zhqiKZXQOH5WwtF"
    b"h1/LeDm+XVJr2b2lk+XE34cylm0xM3rwfIR18FBiz+zN3hl6ol5jFO0m7iERpbzrEBLjuSvTw6Rt5oblhlcLFOHrjoDk2v31BE0CF5OKHx1Wdvwq"
    b"zTITsGH7Wc/Y11deBMn4szTpDBeKgd6Zok3lmLAi3su7+nEpRc8RWf06zwKRuoKzglgHjT9y5Wdyi1cImoxWn59c+EvflpVPDmGsHULLsH3Nkpa/"
    b"R1hVjciAnrDRNW2vO4WsalwWbK5L2xXlKpe5NY8rJpu38up3ilRSQrOKDnJiRl+kOHeqdz5VtdXrIa2rGA9KL3nl675wqGwBZA34JSNTMkD4X0zJ"
    b"v/ktF55/WXhFPz9A1tsSFfrW/5CkP2Prz+jai2MrRErZOfZD9SNpqyHgssUWAlLOXW8vH/JBgym3PxHEcMRIZYKgyVc+sp8cuht/Sqejd7RJ8SOt"
    b"1aWCJ7w9Ug8Ng10c5O6P8yoag4fZp9hdD4JwG6LPAfCnDP/yeDXL3NTbn8ymuLcTgoOWEy9s3kSMok9qt1FTryRRFHMEeGBWOcUom0zBzGt1Y+43"
    b"Q/EJE0iXb4/dUm2gxSEU8CYQxnMdKnwSUZ6Q6r5D5g4fN8H1jGXaPNAnBmtgHvEachR35zboRgEl1lxMGKS5YaRuqB4hFYfnNJGMpbAVjM8VO8Lo"
    b"5JJh0tP9g2NSEiGiAI09idS64va2mUqDzjc6gdZuv2SoeT57PSAtuRbrHZg8S1fLSMAdR15rm42NpR51m31UZM5QB3HSa46ypp8WCBa3e+okh17/"
    b"lmbqvMV0gFcx4ykQj2Ho0br/MoQLHUo8u37Zaz67+5M7aZJ8srI4c0w2xH8X/xmZuGmtMfy6gHDDwrOuUYoibB+pUeAvGzln8DWEbwENgc0RKyw2"
    b"VR4DmljNBrdjFUspfLW+gb87ZCow+VMKZaHPc53OYI+YxEy/44D9dv8LPW8wr+HDwHMe9euzx2j4i1wIS+rjCq4WIxurEo3gTW2BpWCfuD6qMlqG"
    b"eGL2hyLKTpx24h0C+wLuHoRlTfTVFAkQdnnieSNssdDywtiMMOHbiznL72f1LvXBhsWJNbZhNPz3sUINZNWXhWll67lX8UWPlMWCEtJ4s1JaouC2"
    b"VUR/mwpt0V+SaxQLH48eIzBgevA/S6SGd3OjX/NMo7pSoJ9epzYNT6ngb24e5mSUUItjPpJAgJ+qbi8YIFUviRlCekhICU9gY0SgqcIf8z2LeS6+"
    b"pGwWTyEasVtmZnXUQEimXWO/RcTxhhsev0JFL4na4Q6yl00aXd+2Ed4qmZGUXY/lrPUpqDuXh9+/EkV2rR1vCk3NawG2zwVnO2qWmlF+RGwIEKww"
    b"5qQAk+WFSOCckO73nQjlDtvNn8H1ex+HpqBVqg+Tq9MnEOAXrOHgvYSOa2txH69X/tYRuazj7/uxt6d/c2UjZ2pXrmNeKmqfTQoofZZIu/rE8jmn"
    b"zFpRWU3XjSam3yx6VA4ZZtOz8tDOxt1IKk569UwmfrqDMtUcsWcFrXBTVL2np5v465bz7xK8BumOrwCfK/eD38pRFOT2kRwRCBXtTQSWC9Obl20j"
    b"Rdjg4al6Hzszry+FAu4OWEDETPn7WTWC/QqaGkM1fjCBEBhXVpn2BfIvsZjLWyM8HqOaefO1PDhXq1S6XBpOIQ0zZFLrr88g/IVX4kGyZvQmm0Wl"
    b"i3i+ppIk7UQozBo+KUMpHwuaIPSgfO1SAlND31qIocOsOGUtzaMvc8ZFqyWxkFocxNKA0NfVDhGng0RwU99Cj13cx4/o9nNYcbEb4VXw9xrsmDxD"
    b"bkMMyVO5H4/jwFzh7Zz+XqSZwmIAG5POUhqd5ra/7ioM7RfeMkcLPoniw4DBOcaDMBOYsRqdKdDGqKHx+nPshhY6PghcatXu99x7PYID4SUKVRNk"
    b"0E52GdsXWQdIGT1D9WpBi9nLAt+H11jf881Yz7YzMmxe/N7/uRlhIhxqSnwcxT8v7U4bXnJMU88yP216tG886a2jrYiqHFnTVCwhUfA9jPHFKRVZ"
    b"5eGpt3ro3SneMvmok+CQc9wdc8NZOydNLEYhCi2mUnB0IPf3tYblMH4Ca/tXuih1irpSlL/w2hsftzuEi/YX1IJCxm2ZSjCfabk1UyFWCxdu8VG0"
    b"1K5RflUIW38GD+tn/dOKdV5o/o/KyRiBD7sXROCNtaBkh/vASLdE7lfLKlFdEEmPjCpjPUvCu2HxmlSo9fgrfzKlBhI7TeN79PPPTIw4ewPJymed"
    b"BIpLHZGZJ3mQ8Y7+EoSA3yhyUEsdr5cb6SIR9M5vm/uK2hzwF0wvqepA5lIE0Wey2a1LRoFy8RFNgMFmwZZDsS3EjVsTPslrtCMwi/NtKHljoULY"
    b"7yNZ4XpIeDZlTvpURZBYxavYY9nIOz9pCAksf4qJfSfcrXTcRkUT1PcOY1hyVshrhMRst8XV8nHcqQUli4DlRtWjTk27CuyDzwt6z/Plt6iF9Asf"
    b"beYpTzZAQrQOnX1wNEcJsNw+5l5rXNxLqaaDlLGzX6OdgnIZf0fWlVJMb7CsXXdDfFEp+lQQZ7qbIBM5CbdkrylPmMsI/tLc1KjfrChuXok/f/fg"
    b"1BoPEJIGBqhT63wNcfxkFwjXI1FBqB+rB6LtihyMm2wXge9ZyDs2WLkyx4duOzYDqUSnL0ZDcFkAZVaqD6uUyQ2rl4gHiTEWcrq4+nqrJZgV8RPK"
    b"b2DP7O/2Lcjlk3SgbqxIihUkk/6SIAj+BpxnNGpv3LfQPj+TgsX6UeRIvoLH3lRZwUcwEQl1x8KvTxDMzK3hay+mIOKllpDBrzt9VP3Y7fYLCFi6"
    b"FyWOoMRTq074mXlhOPPi8x1ltvJzXmyHYNcij6S+Vl4W4cVFvfSN6TirXHniXZjb0lR3vhCrika4dxNBrUvvW9scN+lTkt1eTthp62wr08cWjcwd"
    b"s/inOS4bi397dKXkKRzsZR4ttZsEHChbRCCfBVnhISQXdy048oZLf4JI1sm80dc7wMK/C89B7LwkSVebpozhgo2Or5o/rPzRHADvnVSKa3VMfSal"
    b"sPN+qEyTxo/Z7EguXeM8C/WwF1zhzCaH3fhH+5SsGQenqEfwpxvIiaq3z49M+xhtNpP/GM0GsSJ26m6mR6quaaN2fmLJ9ansJ/yoYqncqGdlqJVl"
    b"St8LFtDfAxA2RKKqHS5dVgvCvOoE7CcnK2cm/Ab30PxixtCzqyQklhDq7EQl8LQSgzqLnzuEFBRklXocx4n3mPv3uDD7Kf2woicDpH1EC6N3UvsJ"
    b"2R92y5bioPsj3Tq3Sinf3anG4TXE0JIw76GLrt5vUBM0jXJLc7ADi+9TNCPKKs7XprBETa0ls+RKn1+q9giEieIPOAM65MzXZo+3G/D4TSM4Ezqi"
    b"jkcpO+bbqwJ+WvpSk0rNoneh4UNFiHwd5rPCKeM6XwUSwypIWZf7GMEwBUwaZP4+o73cEENan6Q/loslcuntL3cd9EZwJ4B0EbgqesZPnib0nahn"
    b"61OvZhpyyZyVxZFiPCeWos63uwQaObN16dysJZLFvQ6cV1tpRmkqe+acfV8TGkNfNgQVFcDOv1Wh/ZZj5iqZaanhugnojWgHFM+ydLbCZBY63LWh"
    b"jCapd9fJVue7Fzu1ccnuiGe5yoHiPmkzf4OYrlP3gz+lvAqLWChstBgrPGU2StivvyKsk+HGv7Oz4H6pAP0EvIqMwLxJa/nTWx3eLdMUQeHV8jNj"
    b"ycQPWGCPK552eiDM0RY//YcGFmKGLc/BCNZLuvhiktjdVXKEU3W0WkPaAebysOVUxYJ5raZaI4L9UKvQqfHDrwzjkCd/+nx98913pXA7DwFjp2p/"
    b"UpWYUQ4Jcpj1hnzllVrgatW5r7BLGGQf43UH+QR+1ALhln63WUS1eY40xi5uoEdYAzlelVYXO1sWhWMZYfOFvGUvWzSpdXrIoB+edfwBnr3fB8jU"
    b"3BnOqb9r26LqLG9z7T6aIveifhCT5v3azSXlOLsQEmZSEKi8mJWNgQ6MeEbeCOqXyeSreyhpWgelIvVH+ok8dtF3Xsy/IMJ4yqdG0c2/IKLdKEfH"
    b"rYxoCyla8YTmBR0cPZWD3fxjMqI+LE6LFoJT4GpYUTfaKt64frn5QVfQyBQYjmgW0IYkUdCr0No2/3SydS48IhMMdCOtB3g7opte/DmjMSPgDyYx"
    b"It7kCFGytrnp0i6oe+ser+Npqk/y6xX3G4huHKKw3DEaUKPVgyw0wQkrde3JvCbsphWiiO2UFSqNf6YyK5/P+jDupgpNj8Gt1kIlJujqcNhJwS2L"
    b"3Ul+BkOxOaoF+3erinZiF1fZVg6EAQ05uE+8CMyw8SnoV05lDKVJG1mRNXxR2XI9mlc5vHxB2eGHq/yts4i6YnA7jeC4zuIPd6dWF6DIagNaIAPq"
    b"KkGprlKTbCJXhW2jlkQ84KfQWxoKTuC/dd/f2WdDrudpVZ3mQz+IRSWyieR54dTYHk0TSLWkrCVDY2wTrrW4GlKhnW8wPg8boQ58Sqn0i/WPoknK"
    b"7zqo2/OtwqV/d+z95OBUp2NK13wcVRGLEC6jMZbe0ZZiZAKQRwazDdKSv8etg8X3AijT/RBqFyBW3XAldgKPNWr0fCoNJry/+Id1fkPBq9odC/NW"
    b"1K3EomquyvvOf4kROewdfIJP+MZWe870d/H4REmoy59AxFaZSo+XQmbwwoeCAhNQKchqTdTGLVzxpW28v6K/44CMKPcVOCI+P1bZvvgjGMY7c+07"
    b"82xY6J80+Uac+4XVnYeSMsAJo1fyxedi8wiiq6R+1Kufq7aaUdoDxc+Il4i8asnBfo0hetzqC82PoZ9s2BoW4nUBLR3MoPK83o0nu0U2CiHufHLY"
    b"Cg+23mXhoYeEu37RO2T2IzQY5oBZOnUAfoe5BVuYSSmU4XQF0V9gdqyIYwDLTb7CSy1xtjkplkYdy3sc8lN+cncJPeD5xmfq+exYAusCHpEh1o6B"
    b"DDAMTdqxu1363Xkfe2rhkQmrnKTyu4GvMIakcoTtSNFf9rqjOCCS4CSDnHWoe3jCL/E7IDag7mk31yYWwy/rnsxrZzjRm3ZXrfTvT8gbAwxw0gOu"
    b"7C3dDlPXnqeci2xRv8bk7Ng0Gp33W2a5THlJmZGgrnCKxQstcUwF84rVffDNZ3DLYhYg+3e8flOfwojMR/sDsMiHkkE7LeSSny5fNyW4AAS5N06P"
    b"PeEWKSXV8O31ZFULqFUqVtJQY26ayO7r7sI4v37cNVyXDFNWnbK1jhLKWIWZtl9mll0PWY5fc6BLOblBY6pjm9qiFFUXY4ojzq7bclcdhZXwMiIU"
    b"drI6rFftEuWW2n2TJLB8/dvNPcrD9q3atCfx6aEq3jnxSDTgVeeCrwgZtgV9Lp3QhfCD2iFs0QN3JxbcNqZ4+dCm+DbV21z32qpQ5spOKSj89e8o"
    b"vVpn37MoBD+2QweVs7W6DQgdZ8jE3FgJfyaT0J9F5XRIE5j4T6z9y3oaT0Dm6OOQmCRXk4n4QWPE7ELr7Se3o9JaNGAruKrLmCunuujlz6seXqBz"
    b"Fq4yJOQrIrzlcrviQla0jBl7EGPkieevh1EbAcqWY4kMPr1D8OVv/w706vudqePFuRRTXA3MSWtu/GQhPykWru6IfHrFjQiyTNdBOI47NqConfGw"
    b"oEUCssE6WOZErnOP91oRfHwlrO3c6YDgQyhW89OQLu2y4/KUPCUXFlh6ipm/KiVw7kNvRhyqu+IDh+vkEcHpOni+LpRJnTvU0PPF0ORNKTSHTYxl"
    b"EN3LErgr5K2O1Iza1RQfML3PtS78fBYwgcjpVPClKGDb6TN0ofMgbgE++qLbhTUsp2dB0Su6ngspXHbwS6pGnlg6HrK8G/w+JPbiDWeHCjebuZnW"
    b"CJ6rlCS5tbPM4NhS9teGc5PU3UGQCBq4+QIz7e7vJizaokfeYrcKBVBGT/KiXi5OdxgckFgPY2yu3IBmCVbKg+j6RAWjeMhmciDO2g+0LpXduvxQ"
    b"nhUUbie+gi/AOK6Mkgk2kBKcIEikLwghE7ozdaPHMqVdLZkYg2+8c8PcBWitaB+6j6nco48vHEHclDDPh1kZoWc9rLgHhHi6VFt3a6tHAo3/SXnG"
    b"22vFIhjtc3xlPFK6Lvtu7BqMXxqPBl0BHUnxAPI8HsLKakCr7Vi1i696oDyGIhahc5QW9ZgtrixPeVqBaXZMCN31qRNn58lvzXx4XsJ9SR4ye/1Y"
    b"svNLotO6jAFMbejU750lTELlDM8v/V8+KB+kQ8iKAj/EAsLa3d0fK2WA6vfgpYLtU8GZmjeW1BmBicnHeidoHRG+FMgcaE8phP5gkPXDwBpnhO9L"
    b"l1NImtOSPdlVApZmG63wGsmem/Qa6LA4BH2HOmtKt3gjoZ5HBpWuOqccoOe/+8eiTNPfvHQdNL4vX07TpOhbT6BCM7VtWOsAhumzqg8ozSD4ROAW"
    b"KqnwE7WibsChBne67KDGURdib1zVl9xR5xCk41XesxEp3aRRsNiZ/K0h4I99cnuQvNq4Kz5ivKzl6zUcLuv3L1o/+stx/K/5QFW8tkegvFVvZb8W"
    b"IASkfignNmN2Lgjq7DX6p7oSBqRPXgjGGEr7ruKhZeUSEH8VhGdDyy95+cGLp+KP8rnSnfZMm0U0zCDTImRnd0FKX1g6j0rhznPuzRO59yv7wZ8e"
    b"7ORs7skL56wZ9HhJg2zwm5NZgZj1iNyLyliIvJWy+Q3bKYdLMadJQcc/7GAWR8lKtQ25Mns4mlIjCxbkyTqO39wRTGjl6k0jnWLXWE3FMBuDm7v6"
    b"lHZtww9c0yjdAzwaMhvPtM3vMJykl2gOQ+gFKkjm8a4DOF+K12JvEsg3ck2MRK2HUOSPFjv+O0KWzn2BuYITiZk3biIvLDPMcU2r7cuNNCLuJyyk"
    b"WQRQto092fsDY9UXVo/syClyH+EMThlLOqVsgBmrV7NQTnHNAAJV0PV7Z19bdQr4+enruMJy5HjPye5cYg7X53dzUuF9+ZHLBhNBJFc3NeLsNF2O"
    b"qrfgpgg43fgFqP2spl9+K//O5kXTZ4YbyvyK3/4nfX+T0wc5z75+UlCSX3A6D1Va7/Hw0gz5RNTyHYFLOPDJYggmBbH/aD6H9qI1y7Ow0HhoQymX"
    b"wDNT7KeDY5Sqq1h416O/6E6yhKL73BqV+kkcadKjTNWl0WrC9dt3beBgOnImsU9b6XLnY8v63qXLtYzSBWyymPnQOeSHVKQvl07TYa4sE7PjD41b"
    b"g0hr+F7dIxp1PyC+OEz4j0N/SWM5youIdLEMS+hzP5nul+YD6BFqCCiKhWk1L561GvALobKZaT89Wg5uEKDQS6q+z1mk/oVPEzyMl4iTWa8tRNck"
    b"ty43DEXu/RayEsWhvNJaInIgpRfLkzAt/gXw6sQjio1U9810Tc5gCvlkpWYKNPnZjtY2OY5ku+6rTr+Rk1Eo+amCArC37I0Ra2x2cS38IgknSq6B"
    b"iu8m70yROtVzQAMrf35ohlF0uO6UzyiLrvUFhvLnVCCNU8RtCapwanIqyIP0YEBJBAkvVng24itm1Axvf3icBj8WD0FnAQKFiwpsLdDAB/Qps9Jf"
    b"HUyklJZlkCt2yGK4+cNU5udvQaS1Bjvqx/Y/igfUrd8dKrCjzpvvs0euLN+KwPACfZz1KSX4wfCiYzpNdLRNvyXfmgqhrd4gxPHDaDmY3DFlGvNv"
    b"8UiPR4T5lRoOSlL3wg9LVsSjnNMubDeLPzs2+1uQHuk257rdph0OOKEd7zRDtI+T+8mN93PJHCCy8koeQWtzGtHk/riz2zigmPz5xx2W+xJR6Le3"
    b"wmfk6Ixnk3I221Ndbk9aQ7KHxmtPEygUPKOsL1KUthztgiY01IMo0kGZ63lkuuhqjUz8EeiQBV+9SPdkEIdiIugXHz2fe47dQwYhkiu5cKH4jcy2"
    b"5QFDNGkfH3pB8i8dYdWvOj6CPaVbSS26+BZ2dxUD5fcVGxwUYvJTfL86PpoC3ujIKrMKrQ6UMLzUJkJa/lyqH9MLLVqi3iciTwd88SxumRvZwdz4"
    b"xoRvqOhlj24FP8yJzxLh4H3DeZO0l9oh8tTd68rV8SrYZ3JrSrMf0MyPstA347KiydtqbZz9x8xSS7pRmYiFXXn9D07y3PjNtj2Kpqjtv9Q7/Q1n"
    b"nh3pG6y7snC3lTyD8UU5NYooqlKKz0iECVPUn0c9mHPqckQ9WjyF0/mIht+9z2U6CNbWRdxML7MgqmoQ3ueCLdwyos2OeqOYOca4lZr267F4jtXo"
    b"FneUoQ8mOiI26unuA3uxxdJWxyXtR4nWPnhOJOLoXVoQHTgmbp4BT0WXZ7YrK+uja0mNYNNk7dAjsaPzwo8Kz4fVZcmIIPYBNEaU52em+8EOkmdf"
    b"pxxRgTEP6HVE1xDjNTgEM1BFhZU0zkFY+LGrRkiTsxuVaANuHlFZ5Lpra6awHEJG5I6R/jLJ1tgo2k4fTm1OEirQHk/l1taQQWSzJsNZ35JaaVUb"
    b"ZYZB5BBJP8Skp7RWoJ+kiAtBs3yNYbhNEDh504Y12jhAmeP9R4DoYQIXXHTTOvRSU45IhbHexR8MfhkHW13pwZIU4XKH8c50Oa23ZmQy4Gp2hXp/"
    b"i/6zj2MpovuhaxwkfsjKoo0zrzV2s2PRqv2wUKWcNm9WiPJv0hCMSNh1JL2xhhdDUGN7empE9+Pn+RXf3BPC+DFRv24fSCkzJVYZIbeHZlvUj5/M"
    b"rQ9pwq+4wiH/qCjgwVSZd/BkDz9lUT6pG3H6IG1xb379VCPipkUsl7XqiyJJRq8uDPHwcwRNuHr2FBnIVzQnIjZSjYrkSEejTenAJUQVou2JYOB6"
    b"T6ukn7He42e9JXe6hmgfoCI36QErA4+CSwQl9jrAVzDmC0qy+8GMVnpdo3AlzYLjpPHhPGelgWxPZxqjwEPPyx2eHpDTqLpajoxsB7M8EThYuJ4W"
    b"ZT0Ieb+xocafW0BGV/khgPOsoHSHgbUYxNcJd8t0WlXhFmy9JoSzq27h6VuNqMVt6WYrJp8xa40gUMX9EH4rAjmhiBm/ZLgj/MaTb4yCUhBPb+nK"
    b"gN4XEWrTENTnj3mzU9sI0qkQlm8I4pPjU6lpOexVNHb3FvYeldTLTD4LMs5E59LOeUI1C0cbirrHS45l+ZsddIMPGv3gL5m9yhk13wRUUNJlS3eo"
    b"B3y6c7D5xlFOSDRpRbwFxhiMLyXYx0jBICvU5D3ObXs1t0ddqmsVKz5hVZ6CnL+MLkynqw6tBbFlDtyWcIOHxgGdS7k6DnnyDFcs6fexxuo2/FHs"
    b"5tdZX9nM26VDHOze3QLgVxZs4bvYxoT0neRElonfZhknt5T4OLVWSFxxbsPX7dlWf33fEPIdRziZyx+QK+gtO7kFffFZJhfK1CJI32qBIy6j7mL0"
    b"4Ab9Lf3mMNOzGO7d7XBdYHYpOXF80xamyGV3VxA5OwX6mC2otFSto2EIPCOJhjODdYadIWWmJf2CBwJF0PUZm5Sje34KtJPYQDQOzBwCrwau0Ktl"
    b"SPsag2djhD762C0KIicNts0CE7ur/yCDzFQXJRz56lh2aQqZVrmu11OTjZE7koJzqX9Dd466tM7zlH6GpXDiysVQ8AB6qZxiQ7IGIanoDg9pmGjg"
    b"BxUaSTYUdMzJJAH8Ga9mb1KQosY/qzHjA3TQAOFp0+y19cHj10H48GWc0RzHDdOzrCT+FMkUfCXK7tPCAPWlnzoTbZXLFjjNKxinh7vy/rm/L60t"
    b"bsAlkcOHnSrwxHAL67LE2Tz45HpUT46OhGhAkSFoTshppr788ilw5zeK4WXyCvLC2WM+HLStqbPqE3uAzzbkuyzuC+L2jkwK6t78urtR/S7/1re0"
    b"TWFKTGrCv/7GzeK8rWQsv4tZtbM20W5BT/oKqWqMH8eX86QvCQLEdKiuyJU6/h0dgg0eaP14OPeTNfRmjwcL2OnwSy67itK+2iybFaRmuYSEu8bk"
    b"aTWbeSXDisL6euZr857LLs7quoB+fIessa4ybosRAxji6vBcUh2u0wRKftrmfHA7U0wmAKMqemU+PC+ACk8xhaNFIX/BNfOpc6vcCyMUj5xbYjy3"
    b"WlOV3QCFeH/c/StJzh2TV6R+gPVxrDR0JbFoW2P+IQRhctLZvL4aHRiGEBwYOk322y0/ZXie+CmTCdX4jeJg3IaI4p2TGMJHJo6Vd0vWn4WhfcBR"
    b"pOe1NahK4PNofM/LlY82ag2h/iDZTLk1gxFc3Irtb/3Je1SYEAMMg2SsAvYIe318fmpXPbe+OIVp4h/F4J+uiP9qX2s3ebXP8tPAcPzWJoL8YJhZ"
    b"Mu3fsgddUWluA0UVpi2fQnwkk3DFzaIVG5CQ0MqbuT8RfD5+8ouvLefuHjnV50H2TbY4fKC3aa6V4luBjTXxw79r3yLVpkoC2Wi/nk2DiN0u1CY0"
    b"fPV+KAkTiD5/p/dXnAyIyep3Pb7egNnmQsGxeAg2iIUDakWPMs97F4e+cHzc8OOWrdh7Oz9NlHu+Wonpn9+cInAnZleE00vONkAyvjEczvuLd6aq"
    b"/yL1VKmCCtaqUzUxWB0VwncNTKN0bH5U5pFpkB6TSsHrZOoEplVGQblfyNmrugTcqfEgwG28SwyuRoO18O9yBK2aEnP9+tg83b/KI2xvSPockObB"
    b"WHU9POQTIcpplCr5Xntl0eDuNelbQZTu/nPGQytcZ2HTWYHFak5xQ4jh9nMGwVHrPqiz0Y9gYO6QCNB5pKxh01VU24O1z+zsrlBVRPdi/GsJsC60"
    b"eJwVpE026x7qYkP4bZN8DIznhm9pYqhkpwaCEegLZ1YQrTfGYRT/PjdbsDfRYhiG3Rjl9SphzWQX/9NQJoCNmja3weJOcfgaKA3kwy+yREwYp1Db"
    b"0iBCxstumMemMFvd35r7SejoFgrFsv1EJQchDDDx+YYCi8h+mxLzuX0jMIdpIkxBLV+KfVuWHvGz7yAlmMw9cR00bfHt4cjPgn5FIz2qq9h0PnHB"
    b"s6ocpzBqvkxCbbsYmQdgAjseSowPF1Ncn42zqcPbMVRh8UauxASPIayL1MzlP9WAZDrOnG+G10EG1xMd06D7EyFqq6CZkrLjHkKhBJ61Whc7p5wx"
    b"p/p5V2bXCodJ33qD2MLnk6T6raf523P8HXe+VOYvXoIEgXLnBkyJgSXAG/4zwH2o2y8w8DEYnl9woRYQRSyZJGXqoZdAv95wM//7f//n//yP6vWK"
    b"6f4//vOaqgr5z//538fY5lNR/teajnX5Lx+A3sd/QZAo/q93G0bhfxoc+a/3Cf3bRlj2v94n7p9tjvin4Zl/N//sRCHs3w31NshfbwhEiP9sM39v"
    b"QGAE+aeh4X83f90i795/N/jbiMI/Hy+KIv///F//dzWN+39VaV7+n/9va2j7+1//6bL/oYx7uf7nf/+ze9vvvvzX+Hd0/b/3XGVbN/u/YAj6DxqC"
    b"/r2vaLe5T+9/bVc6//e25v861v5//OdLcum//l4H/4nKf2cvnBHY/yogWnqJmf2LHSN0FMP6/2w21N/3X/F9Yv7/HtJksxKpTrKi2BbUhHag8bZH"
    b"m0EnulGd1BZs+nbgsl6bD4yiCjpyORyzCpLemRymQAzPbzwjIExr841kCwoTSnpdavZ1yRKugmxoRTW9sRNozFFf+1eesrWUCk6rCd/YYlKRiECZ"
    b"Ir3DWQJzw/7O1jToJK0xgUxE9ULh03Z+cM7HKPI8tCeKyrBQ8RGyPRa9/gLSBvJE5fe3ZMXfknhnJCofXoBlSehbM7bVPHVJSRP3X+PqAQq0Eyie"
    b"Y38tOxglwEDar1RfKlRCNYYrCSkvBUkqxtDVJtINXMqbjPWpJchqK28TfE5yOWQkPyAPkQlR/ZppC9uvoIvThHLMlKPCT2zEiAlff0CdG1gu3Y+e"
    b"QhDKbHPYAJT6Xi/IDDunuxroHerUJlzHk66ohYLbknnGIUJzHrcsLGGHE5kKCI/Cos5Xce1toh3ZIREUBvWS/M52zqnh63ylS8m9u0UZf+zO1/DR"
    b"qgLYSQFiZl1shMCKNuP7osye0U+XWSMSNpT/hqyosk9wQVmxx2m/kxCkZ+acBsjKK2EGr0kYg6d5Avzv882QkNlBfQ1Sl5cAkHSWkrW6UH1ngSXz"
    b"Plr2OEI+KRAojrLwiWY6EAX+fiR5WyBz0hnuTjPXFbMU/PyjgU406dm6vKkDBz8BqZxP3xGbCle2OeMIqwOM+U2PRI8SCZZHRq6iHlOfKEa7F9si"
    b"p8DxWZD2D4KqfbgOV+yyAglF+lAClY08VQr2PiUTVshe9QxGYW2lFIP4WjD5j71SzHcPqU3eRuR6IbysLGYfEcuOHAXn2IBlfbZCNgZsgljLEoao"
    b"p6VxPo87L8A1fWcRfvkZJOmhypIDjRZv3bhkXQYrUGnGlXVG6l+HvWLinZ/mAvKzyvvJbeSJd+Z2YOoPSNFj1HHoym6hpEDfXASxIlT7GwxXeBqC"
    b"ag2q6kLh0mG/B+hj9sj7Fl06RLF3vI+dbotGdos1P07urvftR5v4HCo8JemzWtZYneWqsPWSPtPQQJRpNETkxmD0qzjUslTpiO4xxcUPNy8/KNoJ"
    b"zhUzFENeoj8dXFOxP6hUXJZ1/c5NC8EdPMXNub+V4EtPsR17caRmFryZcNjOu7ZFW0RNXESJX8SPnJqckpqpkVtMXVmTbWOxM1GaEtqHogaykLWH"
    b"MrBNi3rL3/LLiuxPSl0zat03ss1lNSN+GM5nRBYSmksfTsJaNFDackNhu8WT5h9AILELmB6wWcdcpfHZ3fP/S9F5a0cIQ0H0gyhgyZQsOefYkXNO"
    b"C19vXLnwMSuk92bueEHKz0FNvHPOyX1un8VoVEQL8WzrqMMVP1pK/pbHGOiRoyv4K9As4fFxJT9V6SMLyKsocLZGbaQcnLhkbwgekbq1PGBCeWuw"
    b"B6YhqIAnh8WgQSHFmASGsRP2gBnxD/9I6k0HaHKifJRl8Ln+qORcFzOY3cge8LY8WDAofzc8hcAbe1RgKeTzw4qeUc0SC03KrCV9vITBHDHMSva+"
    b"yHuZj/2skfczH3LfYHNHrXnqNPiissAlVA++WfZpqKi0XdhgyKgrN+QNJ8CRemI9RXVX5Bk2ibT7adCMXgSZrtTLMC4r9aHNXCoS8evYztfJCTs2"
    b"/nj2xtgTZMk0+93yNzMyYSckIUJODsvx3AelDownT9uYIMmUvo4yfBVViAm7uTjjKx8UZyffD095k6eTDK9LKDgdPpfaPhe2+VPcPA3vbxIvBKrx"
    b"bNMgP+2VfkGcwVvzEUotPHM9L4egv3UFV9yEXXdnPl1htTQ2LVn+BSeW//8XZO3CyLveRPr1R/Y2Jt/IKglt68tt60S8OCEKsia8mepuTHe6pmP4"
    b"5PZvr6WlgWXLnC3q7ZK3UuWJLxWwKWU/rDrwGb82tMkUNZIbE/Ttfk8/R8Ekj0AVOjJ+d88JCVMwYorFJ6O6qVVdOinnkez1w7rZBYTaAKuwtY9B"
    b"6YPMNUwzL7Dj30OknrQuAD0KltK0nfUs62AArdefgcxCaKNKEHQfRgVL6ZuRYuoHv/PbA708fChAo+GH+cANC2LgpZ/v0qdHHWsVYdE9fA9F5cPh"
    b"Le6PGmp0ffAxEqOT9nSeq26CnNLMVtGGXeHGNX1w+/Zf3YrxXAnjqLZEVLjv5biTVLsfd7tjVTmmj4Ptj5d0/wU+yRCh4+bdY67n9R0pqtxFVbPf"
    b"wE80kV63jfKscnVHLcX209Ngxu5rT++vTASe6Qq+UDn30gjXZYOrfXcJp9Z2rXjWBJHkXaPlh9IRkreHy7DOMNAtd/OIBaxdtiDlCJeUuPIlDPP6"
    b"ilHD3iR3DindekoY3Uzk7mYQf6sJuvN/ZmS3sP3dkog7NTUGurXOzb51aXw3HVDQN5lb59XpD01fbyWvC7M+LLdAwgLJ5Xj+SXFTKhsx97PSuWKh"
    b"iXvn5hwvFwtDYaGNCXT/cUR38kM6vTvbX/laRA9I1WDOn8VpXHT7C9kZSYdoo7qQrVnrsh3g/suqVWnKD/F8eMnBCy6c+5t3pliQ+8hPentHXBPJ"
    b"nu8dhT22COXcU7QnbXAYrhDe6h2sNJZWaIMrT44+AGFt6yeBHLIR1UyEDpLj1X2n96y7crM9GSU8dMZY9XeJjGAN1VLF6mgqTsHb+YrDvzDQ11MI"
    b"nX7HHKmJJ+P/t5j9AbjoPuFnB9AcXpllDNsoN6PSIELsOtWozlFCprmU15jeQ91r0cFm7K7wQoF6nauK9FFTwrCGFZwCDj3GPiWlatOPJiHrFyUW"
    b"yiu1L9yLJFRTUHXKDKhFIOPi3ok9KwoRFtzCvmfWZYuUN9Nhm2d1ShEPPWrOfBFQ3zdcVME6uuczLacYInFIxqRv15S4icNE9sRjt2uMYPtbfXkX"
    b"OPjcJaCDgxqNZ4KDqTdbz7kPLS4kMY94G0anq3e5IihZPSuWmwopHrfNUrgLNG7ovURlIAidDy3ump/xExsEID3HI2JKIwIeEGb/x6RNKjJD8rPv"
    b"OAmHVsnaIlen1/GGqI/2QI4p/hpHX4blfqvahJb2XEjRuh9H+OjK0b39jSOtZxe8F/nF0u7YlqkwQvmFG1WjaRTPzvxyFkVmCbHxqPyIzODipG0M"
    b"fvo7A4/ypHNk5V/KqY4agZp4kzhcUfju/RzeKUSsZsOUu2AQjcHMA6uvtnEk+mE9w8G1nue+q/BrDfEH62B8foRDmVkiPCz7cMGCGWKCQ74n1gD7"
    b"awxfaFklZJ8UO0+Hsy6Y4JyHB3pAlRez4KuZ44FT8g9Y/vcHVUOnRzRCNT+8Un5uBOTI6tV547vuRVpNAL6PxKgJ0NL39vc08o8B96tU1A9MlThf"
    b"AM36XuJj16TItMBvQ3BVBLADUFxA7Z8PsMvNDpPfDWsqkUoKAmxOuH5rCdjfOQC+AUNAvXmSsOqfON1MMPo1KObLCNdU0/Ir/4Ig2/TmzfSjf+N5"
    b"mzULfDaLVudf8Tp4tLEhGbBWyutsLxHfj+h5s6CL3ldTJ5WTP6cm1ZQm1Gz7v9vutc35QVs1kNLSGNcM+kSaTKS0V1bG152294/1UftWqsEL2xXY"
    b"0hz4r6g01kayMvNcgdbmoyRGksTC2opBBK3bRC9FqEjofhrR+/yTDXvHjehX0T8ovaHph57uy9Pil1Wk68SFXGFUsiy/iLXNDyKWtNDeP1fitUZH"
    b"MFfioEq9PWMcGMVffV+ZLRikaKFS+a+H0XHQaKjWiRP0pD7jTI5SxjpRTJYcj5rEfhOpNvft6HaoqqmP4JqsZE3H1Tqa5QmeS7ZsVkVdF8KMz62N"
    b"71TKy8sTSfeDlwWHrH476BuQ0yT4czsRcf4c1lOYkvB/9OS93qF8FbTmMxbWufsn9HrLO6RlK7Vb84wEUgMhsnNmqYt+hJRtu68T/QrFJyUg8ixz"
    b"qIYmSqHgb+Fzy8Yffhmgy770MXX2wukfEJ4bqxOTSdMobe+j7aQnYj5TbGCHCU5zu2US8F22Kie8N5vRMRLdl/BIEuoNvU9+6+/tYFvHEN2afAIJ"
    b"xY/QuqIbYTed01fCNVq+Vsf1dWxI13IaR7JcL8rPZtefXqTqiK1LsjVV7HwU+ZnVCymSWcSfr3NRBuyT0KFuLQii9h7/b7/stRfz+CatzfGsiOaA"
    b"NmXTzL29YEznQ7RFAgsIbRtMBNyN85rz2embJwTN4amg6ImSI5wuVu0mhYwKrL3/09WTT7JUqtfDn+XLiagkfSY+sufrrqeis1o7JUW2CbyizMEk"
    b"+/mQod5RzGyleo+KAQGneuMvSzeVNePJ4PsnWjI40rN2azy6O46ll/CyU3MqiEREGclDthT6ZRVKjf2+WP7r0B++d/4gXbi3BzswettqsDCl8DG+"
    b"p8oTmMgp6j6NowaXkQOiY4IXFBcnl/aQj+NIrJATucEdL4mYXWo+ouztCjyygaNxfhk7xjd+siqa3ipW+36qYKrUucuIRMmY38R/w8xW5tLvy+lT"
    b"0F0YkXy90vXLcrpdSMiWOJ6RliJI5OA6sk8qPKP1ShGqQkq9AN+BKpuj7gyEVqE1YUgOuUzL1NrJhDJfp97AllljV5mMcnEXzViJ083plCPzDk34"
    b"ts7zGBEIooIq6MOGDxQrhZb68c146jORLTPBhf2LxT1YySFdWULfXzsje3bgxJ5LtLeGBBpKowcygl8WT88VhlSW9j8AEaM73lSopziyaIlWFPC3"
    b"AbB9cRs2SIaV/bkED0g+9XgPWBD+BUP1FYQE83y6rXsiEkeZTHv0/OtyE7KKI4kIMo8nwgpJ9v/ubmCr9ltioaVBfE7y4KscQFpIPNiIbMNxPLg0"
    b"vVSIctj1VzTDF0T97cjHpI2KKsVc0DM2uxupwcQYk9YfA2iVKgdFLKze7Cp5UfD9fQCcOrp+vhCjz9ovY6UYgZo2PdwvyoAr33gzSRvXlv9ygvBG"
    b"gTtASu+EgODewBebmhm6LiKmc/Vdfhhge5sSTKOcBOLTrfz9rtnkIjrFD1/H/jhMowBtDHwAnqjc+W55Y4TV4IaDDg7heC4XyUAuArGmQV9yqFOr"
    b"sgyoUUEdwfhCgqneDoL0jDSjHsqBuXyrSSPgLQTi4BdpU/Db3oXEhoNoqjBKOIgdk1ua7VGOKwTI//JrkAKjl1y1Pciqlxq2QxWFgXbDGXTizXkB"
    b"62LLE4lwzOxdgaV54cH1mzUwA1KQ8MFg8MVpNzkaPo8re0bij1XFd9pKC3S6lPh6I4foTVWk/K3Hcg9QiGIO+neHdcbjEi6rY/H0VMqykpkIwXck"
    b"zVe04O7W988c0+D+GWIDZ07zCj9HlS6tMk3+Cc/yLMMchiv2QHmiTA4HfS8DSjdOOWNhUam9K6H2Gx7tEgNer9ZZv73ir44ApVzJd4V3Zv78P5ko"
    b"KnpuQQvXv1lLi/R4aGbbWtnasJVYjJ9fO2mez03xl+ToczLqC/U4QLbwsgRo3+y+9CJ9uUlCFolqtr479HSC21ZIu8eY280kqhpuGK5dJB3KhT3A"
    b"Ld22v2oU2rOHKVLAWKbkHgprnw0bqmzZcO5y+XX+yE34c8TIZYBlbYGDe+8aPz/R+VGc+K5mpDmqYG6mN4LHCatQv4i3BtyxBleAbQvyKsjPdNMt"
    b"5/E6vJBerILzoy7xVcAKviHJIJAJVqn4kLehwSu4NyvYi2pi1ScMJ+jy0XE6vIEUItijOlVZb4ZXX7SfTcWYAJokIvtwHeKhmHQtW4cK+8uDNqSM"
    b"2C5YsrjzY975Hx0ay5eW37T3yX5QG6t1HlswrwrguSA27JJ7fQDVF5Pwys3CjIyJYR5++hIiJarNYvZwm7ux6zKyABRy2SWnkFMInHuxJBFgNJD0"
    b"cBe3Z9kmud7aNb+KSahkKhGXDYH5i+8cUfFkjfXAR+OcuYL5Jtuv/UZbJQE5hpg6WOcfIy4G+Emlzf/RTy+nnJ+hB7R0XECl2luhbj/WusOdtdXt"
    b"oruXe1AFejbi+HwS0z+AMngcWsKtQfFdej8Zo9/KfKTQAItz5fqa+3iD5bxjwJB/rDfsZkLjWgdGHRafAR1FklK2PN7mlx5DjNVHCQ1lrP/3YcwE"
    b"m2CNbypmobl0it8Cyc7W3CpTTUefNdoaObsLKP4VIVMg0vFuK9wdvuLH1JQPWncTBqcYbwe6v/fbzzX7JCGiwtgSF5A8PxWofb8nojyhmToHcxED"
    b"Wsm11Ne2u2upQAlQgWOoA/SIkYCSQemLC8gQ8dwgGhEF8RzkDzqzHlY2DzLDrg5BLtXF4+nkiWvIVKWWv08aGo0bKQU+DsNhawSlrUoFfuBtj6rG"
    b"eeQjtBvstoiEeQN+MJv7Arsh+WMxglJ6KNGW2d75edMfaQeUrBXJa5y59PeVNEU8y/X4WBape0n2XpjgWODrL1Dq0izUBIqJJRI92WTT2jesY1aV"
    b"sPq5tFQMejo/X5NIV9JTaAwe/BxBAJf/Y2MGg8696TE5gQI/AaR9rfhMV1PsGzkEWHcDtcS9YU+Di6Le9B9S6FaOkADdAalvuG3iwFGlKVM0vu4D"
    b"e7sAN3Yc7YuG4THWcoWhgCL3XJhdmN6Uc7V1uKjn0fBzQpS10wkrwtHu2bzTvK79hcEO9G3LhIPkbZBZ/hqGpHjiqyfD3TGTR6WOnfBG7GnVZgzV"
    b"tzkasAhvMcUpY4ZvlNORtudEcXZVD0cTWOUQ15XNfeAigaWBo5XPMchiE4IUCERQP2ri/Y4VAi0yqzGtlOOaFmC+ejNb94oxGL0Za6jI9F0qxG1h"
    b"7JaUZxq5R3g2URLU6CFMPq0E49vZDJd9ae3R7GwCrPrRUYuG1S6DuEp9Sa1Foh+LhCVlwQJvp3IvNFDRvzkFxAQG6bLfQXfUmVRX3biFGwi/bEAo"
    b"dcd32Nyie/c8vvQPxXOhfePFKUHTMLWOZnxYYoik4jK+jSnVihNhd9HaHH1Pb3TSfX37VGyNuklneNIEaNvDtOIXqmnIQ3n62YSzCq8X4XUcxmuN"
    b"ZYcn+NpufuIffDKgR8B1rUmES8xlJufz1ESOM4n6WUsp0HAF+jRUFvrmfo/zX0QymF+JQ/7LJ/iQUua8cyr2m6vslEmE3Cd6k2xCFMfFp7JGe35L"
    b"19yo1lRhpP7vNDo2q+akK2Zknp+j/C92SOSzHWpQkH5HqQPR5zOBhaPonyxWdvQE6g7oThRRuvHx5obnQACEE5Z+DoM6O9sIbiDwHdG6xOLjVTtH"
    b"EWZM8mKyVkWoQJv4mb6/aTuH+I2tt01A6v87W1AYQlB5IjWZl20z305ZAek1YkdhY6QIsD7rf8iBPvtHhBGNNXcfoMI9yVYTAuJPMN47WgZxslH3"
    b"rl3naJlKVqyYMnasMWiLUUy8Mo1IrGFQVNEIXOcTbaiW885CG3uY8Lhz5loPAg0U89jqcnlGl6vQUv1SxsCdwqiC+k0i2oVyl5dWl0XvsCpI5sJt"
    b"up8PubqLdtoqNAGy1ffsiSegU2nLrMt9Tc5GSex53uDp7ldIswJG15T7pYazTJfSfN42OdAc7N09u1D1+ULNxwkI3WEQVXD4GhA4EGD38Ks8pzky"
    b"mOCYJawRHvPw/BPiXr1/LedFuJTgMFQgGCez3Y0cmrBzeRoTaVj6BVlXN8ITLLBe5ir6WzFnpyDcAnYOPIih9JG5l/0DJMbuKTltnfnsnNRDFXa9"
    b"JeK1xX8sjcZaDKwlGjTAKk1K4ml7ws7+Ta/3QAyi+xOL71Ey39SikKUUljZZn6aHudT6lWkiG1J5L7FuHlGHlkNHwlKyfLXqWQ3QNTZKrf1FFKfR"
    b"jMbuw64Zi5O85AqLu/alzlmCedrUMPcQYd9nmaUQ1zAPhoBz1LEX6UDuDnLXp/uFm7dhpLYgW41qSYqaAYz+HmuAc1dUqTL6+MYAfaSxi3PkE38P"
    b"2HFVMvHKBcSA0/e16TnoBOAvaRCQ/XPwJMUb7N0Jcu18+ltxJkDsnFSASY8IvrqJfrZ+2Ht29N1429bRf82cuJkMdcnknd82hDXYFxn+7HI9Q0UJ"
    b"kcmzd0cdaIfAq9YD2/IiZxt9dpH5m1lf84s/jQtSS9xxuPFGjR9YfOrRT/SPxZdtu/Q5vfBCY79hshAwI4K/z5g7UrM5CkpC9dQNGn7H51DugyXw"
    b"rXEengBKQInTKgMl2CLHWpvfa3wUsN3q+PCjENDP04s5kUitsYzUj+OaOxQQP7Kqs3mjP/bHF37rZ9qvxGxq8qHK8POSXvvFBYnGaJYtr6Ar6qcB"
    b"gmQZP+UvszZd5zfCNLwZ1n1j31kvg0EVKwIC0UYlP8SHGRUdhDK+nUkmU9t6nh3Ae9pUTc0ajFEHN73056mn8DsdZf/kUoVYhB3hiwVh6/n8vy7+"
    b"euINYSwiry3k8wGGCJREZ8ErFVlJJv0POn4RUNWvqvFVScDqbl+HdSofwhGQ8kqUiFJhis5CLM1QWbacEqLWOUm5mIkvyQe36/k0cYMt4kesRBIw"
    b"7qAGRFoNRub4Hc6vWV5xUymDn42Hh0b+h2GToE+vG8YIQzA7UMDees2PP3mJ8lEYVI9PYtwX5g0dwFQMSTS8PLIqlDMLv/BaDKzC7Q4CyhuKiBsq"
    b"rBDvOvX7I5e8OlaWZe/BSAC7IZpJ3JdWbm4vWtdEtgsKdmIqQ5/ixCLvWHN8XxsbNt+CEke6wovkSIIRkAqWZgLXSU6jB7/uB0OZtEmX5QNdgzCw"
    b"StANqj+DtkXEsfzm/4xdsRZrfzJvuNx+pVxz2jQxN2AN0gvKdUUXwAyuL45kUehjaGaQsLTpmhng/dwGhMGsp4R7JW4f1D/nDCxDnqM4Mm/NM14k"
    b"A0hHov4ftl4V3ANJAdCfaZHWW9I5/mKLhN1mLIgTSBvFlgDN48AJOduNWFRuSJVTmKCcGJhSStUP3/3q0ggocAQ6e60vef1HbsC6kShrA6ETf3YO"
    b"rqPM9NPwGfuCgsy7qs6i+cg9UjLuPn8ykZ0apXB87AfFD+99gOfyr6EB3pV0J/GEgvGRIaIeQTweAL4nsBikup7CpgERzTudXKJHKpjKUUo0yRQG"
    b"zRDIy/u6J9QduX58ICB3KJ2UFcswERrgQoCriRlRavKSLNeVZpc2EZ9ijNP25O36Dm3i7xsD7yhJ21a44iixvrNQvIWl9umOF8EdYzwEBt9cV6in"
    b"FcSKQZ0nYEbi+0v9+bDsSHiLg6gjD2gJP76S63NLOp5fRrSHsay2+UrG5u+hESkhNzegiwUWb+VGwGUWgj43+Bv4VmfwLlGKwoNNfi7WN9ASpeOU"
    b"8JIWanSYUm/NtQC1AfYEWV8zDELZYkESJgjq80xH9YXa/gvFwUQ+r0Os//lcvuw7NH86qS5THSNJ70eMHPoE/0SZMdKxJxY5CWCI9IRVo47PiWST"
    b"A8SIybyConbt7mzazpo8H5slO3exOtxFQ2Qn/R0yUV0Ky8p6zgammKBoF3ckIM+Tl3iTKpMBOZmP+VV6ewl1jz3bcs1+VJRxTlb7SFcsDmKpC2if"
    b"lf3j9HHkQigtPT2a0oCBf6jlg0slhcCPypzDRHO0zcpWeFVanYvgEMOtnX6q8b3KUoUqiMjb8HehV1jjCVhDqf+r0/Y2qqa+5zjgIE5fH2QdZewn"
    b"z1qJH5TcTsAg15jlZJeZh6VOcrX/9R21NVVnbC4ecunfZvzSK7y/es7EdzsKdNASP5WVzbPcdxc8NTeZfnpIJvJnMH64A+hSyWgBGy8gWhePva3G"
    b"/txmUdoDvpI3BGITJBLAljAgsTNg3QZjYiafqO91rL1LznBgeiis0pO/MfoRa07Dder0pYhSWMWS2rdX6ijYoM9DOJmGCnWBSu69newmVeyhTZTi"
    b"87MaQl9LE07Jx6xZF7+4rsB1dxBi/EjmR3GNaJHv9LzZuxY9cDHPKrsbLPr1iZUriJ4XNHUk8fg7hezM11xi4eDZXsvyvlrUKmjhcuSL+J2UQ3tF"
    b"kKFyVBiMgV8FMageLFxg0EptstlnMkIyUyZ4GKyVBrETCWe1Ek4PLLpQxXTSSS6qTsbZf3yW18Dz+RhLp77MVjJcOy/4WGtUEAgaykP0KH88qo+5"
    b"jzZ2tpbERN0avx+3zmINOwMtGbdRMA3LNcTnU1AfGFtjJb9cFu8BNQwVQSQhRLqbuJgxHKeQnkbLAknrj6r6Lc79Cke9K7MYlO84qTRS4T9L/H5d"
    b"pRC9GGlVJHsSzVNFI+mJEDG3sk/H/yeEA+5kzhhWYASCWsF0m/NW8hj+gOAOgi5biO510Izd7myG3/teIBzcq7FBHPz+f7ZTeD7IGKna0y3dPEaY"
    b"6E2x8KDEzrcXCgrEsbhCQu5lS+XZ88vTAY1qDmC1/SkIUNxyv60r9bt6vEIVLtPWthzhBnL6SBrJ6QmFQif9KLT9UIfb9f2GQ2A70Flv7QjI3ct0"
    b"tmjyAFf8mDhsoAh/xMsq1THzIR1cHBjPL3PzNQMlzH9sMS7m13BA1UIz/wtEiDzPBEkJMZhlKh31UWxMypkZvQ3cPdSBfP2DDLaD5ZK5dO58+3TK"
    b"MsMm/d8lO4fHf5NE/FkybjFLLs5VwtVb0dPRhiOvDpDgegos+n4yjkq0y5q28Tbs0qSSrS1C7oSm2ZU95Pq2DR0RuMQv9VHZWfmPLKN+o3j+lJTG"
    b"Me9BfRJtbhj/ob5mYaq+wR6fJ51uHZZ3fMQTAfBnUli5lGBDD6wAUapCnKob/wIouLrV+AI2ANoHO2Sl5LoIp5l8tQZuoGop8CwlPy0ISAbUZojf"
    b"a0ONzwyeWTo+D6FhA2gZYprZZfLSiH8xIAkAyQE+l/q7+XIQwXQEXSvMTUM0n2onmGgEfDyGQyTFVm/BDzP3FnOcGelBPRA8DB+LBCjanvJSfvsL"
    b"lHs+ILth4FfzEpOemYrERHGLh3Q1Msosjsb4MNL3tiCOdBbMZqUs1VfuR2cZK5WnGL0xIHAWybv7pu9qBx+YfFNsOUYWTllaboadr+4dYZauC1bn"
    b"qyhes6ZBDtU7njBKVXDib1fk9JuqrTDyFDpmbdEhGOGFe82oQ6l2rULUqbH7CtyZZ77A43Ej4YC+pVSFrj/aNpYfftFDdgFa+cb8kBsihBLyup8F"
    b"G2CENClCDxHbqXoe/l7g3ZdQdbbcyS3Z1W4Pi7YntSFFHB2FAr+5CVGSz4S9VphE5ktS+cVr5qKYggwrrhdFWCEJUUqiUokmOWEB5mTOHTJ+e3L9"
    b"mAYNBx49Ex6t0e0VgIxqLWZRUG76LbNA1bvqh4Nh85sBNkEbG1fMsl9pQrpdszoec0+kZ3Jw5F79GlLx5/vsqwwICClDoSTCRJNftKuxIeqVUfqK"
    b"+7y2d3gNCtfQApnlLzdakHxQ9My2BafWLyEuJ39EY3XNaDX0iEzRMcq8Jo71DAV+KTHnXUErh0nMV7/IvgiWjNUdRW6iHLlZvfjhoe8CfckUi0c/"
    b"V1P2ATqQqZ3mqmUUfB7RynUkMXWzwENmp4uot8hkgzto3hQcvqJn6FB/cb29snZVYUrGsmOmeeqg3GlaRj1qJP3vpgfL26WB9ymewJQ7SqjzpnfX"
    b"59MeH7+Ry/vZ/U8PxD8t4Uzo4xVRZwJRNAFkoMuynF1NokMNjmD02IqFRlRL6S38m6eqQLaACM06ImHPQx08IYTYG/GVsc/PpXDkZLwKXTiNusvZ"
    b"PlmnVOrCn3Gy5dFgVNB+bPOTVwpCewg3YoYLVzNmxOiRislIBGmeqyS/yJAXUMAZo4vK9AZXF9L4uJOjXF0QKwe6HgLppTovHR4oW+eiizjUbVet"
    b"2/H/o2Iufjl7BRNSxCsqpkpdWq1OnGi9cocnU2LeqbSYpHb6gko/MtyvB2HBzN6dN/t/vCnv2KnVnS2XW6iiP9p2Oz/zpGr04BXWJ8MV5cAKvHWL"
    b"MQTO5SRsirGrE5kkk0LLQWoF4JhIZi63ChfBmIvJBa0xriWTg0nri45lzPo9EdhU/AZDkTQqfpdozbtpi+amuf2kxSculGSLuXR4mtfxYBZLXp2v"
    b"LL4jIV7tTFC8jB8XOJFqrDqQbiVCbHvIsq0ogEZ21secU+tg0RkUhnJisFXWOaziRUHwK7kwBJY2TGB/JbADnlbJE1+PCyuZq7TbH8rcmhjJgTxz"
    b"EaeJk6OjFTwpIqW6+DDtRyuhjJ5FXW1lKWzDyzrhN5TugtJ7Cnw0SURqJ/ADgqW13C3IdfgDvcMKbaz1DOXR8gWLqmt8kb3agRBeioV5QpTGy4Uq"
    b"Vhk1D0v5QJ9Xjg7qmQNh7MwCfWmCscssfoB6IwWdvst6eg17TMHiB+inW9kNjdb97k1QDgzNhlcv+7haoXmx3HVJ1fWYLcyZArkNd81pXfFlBcX8"
    b"sDxiy7L5BcEaciydFtVUwf+yibFmvlbZdh6Waoj2l4BpIU54BzSecvnct2Z+5HpBLk181VGwKSJzWaMqjYWeBe7JhwyQym/o8TcUcGPCwlBzkzyB"
    b"g2xcjCvskKLPoYuEMANDUvc9nZ9Ok7H2wAG2K26ajwjgHrVwTuf6Wx5ORt4Rknr+I8Y8A32nxH/zx9d13jmp4IGvd5CWNZACvDcZRnipNQP0Jb6E"
    b"GNXX4m2/CXTlK2Amu9g8TbIuGSU4nFGay8u1t9lwUUHI7dxftRCsp4F3eQMoq1Aa+E3rM2ERy/jFJ8Wmns6zmmhFvaSTf8uMFuDe8rJXiebvLp7I"
    b"tNJVujGMQsrvHDWnpzz3gio186IRpaIEWsSHTSZq453VMmaexrhYtvAo8xOnL/j/fDbGfhfuvT4rDEw/4T3+4OoWwrGypWS1ct+J+PpD+7Ua8J32"
    b"xHH7YoMHRTk11ayuoZ+HH9568blfdkEFnCc41DWaSdjGLjEePOuAALl/Y7Eae10bo5l3il5/dHduD3vNcBeit5Wzof/cO19rp4bGjUiRBjutOp+c"
    b"F3Q7h7alDJncC/rI78SUPqJS2vgdxGtpFpzt1L3GMzk950YRq3ITNB1j3mBLvdfdzHnyrJwOKwPRn5MfZpDw6apQHstWEi9NVQtisgt3NCX4aMjS"
    b"TVbLf+kbrS9ncTfCYXILbqUG+rxmD31XCPP/T/pFWHGWibfSmnKYK6/dghpvs7YiPWi61uaC1Ijc0tSkX5BY46A9xt3SztoQ0PHX5NzZuQ3rdGsQ"
    b"BPbPy1KZNjS3JyssmbuhKzoEwThA2m7WNHpKMKA50ZmgF6vwKArDgsWmQFZaB5lc/DHyrfQaHmuYKm6U/sYoWQMmE/TC7fhsRcruyLwumeiNDKHH"
    b"VesrXPT2xlmJxMtyW7XZRFcJUoC6yaIwYtnjKL0y0vq7LiMPFPbWd/ExIuU88JEikQ2KnU6NEcF5WYfXcC9l6GgmC/CK/Kb9uCreyENTMwcrN7V0"
    b"axA8HxnFsVVXR+tvrCWPkejD3UQDV8eQGXbjG/TKhgvw/fUaAvVwUcUV7Zz6sJNnZ1E9bj58N2iu36y/9DM7GUE0m9IR6ffQFcb+YvoQP6BBkq6E"
    b"192ewNOpn4FK+6PPQ3pZfWpWJv7381UtsJ97WhngTByuZ/k8Y1YIl/0D8RmiNveWsPq+D5oVuQ9/w29Q/qEdP3+T5bkK4aNac9N8ZIK2Hl8ymnxM"
    b"8hujmfhyvt3HkfFdMe+5kX84l1akj2u7rV1uDANiMoRDJNufYraNW969mRNYJiCnfJ/wmohXz1OwobbfH81JzAxau62Y7xAi9AcqJL8gPhI4BBcL"
    b"QtMtZK4PVOJe5iBVQtbCK3IggG/cmeHf0VCls1FqQ3bsN9a5m/SlSw09jtgPDz5S9QTDOjoz9+LnAGFNSJsEVmRt0SiMc9ebOVwnjfOifylvH0dG"
    b"Dydtn+OoY6OcObIGm8u0YHLjQ3Yrg/xcMr7idnQppxJQosz6KX80NW5+xK1Y80fcDF8cQOMQK4wqQqxAflDmq8QKj8ABMI2odgegVppo0rSD3Ipm"
    b"bhYSV9P447wzxqQswY/3YiG8z5djnjuWlnGeEfB9z8qaVccg1Ixj+l+08UHkE6b5s6Ev2G7f2pc8GnJRwsP1S9YcOSZs+McDOb42bUTKbNffXI5J"
    b"O3hvlQ3uqf0rSSegp69sJPXvSIHWjiYpqcD0orw6PlF0xcTlqRc9WGWnIAB28iWgfSbWTR6XgSY5FsSGyC2IShOF8Iv1xkz0AGMpXhEPM9TfeSb4"
    b"AlPHljkGEu+dNa7W/M2u6S64aiJ/AdampyJMJkGWUmX8Fn0dnluUcU3mb3u6Dd3xB99yMndk5k+2t2KVCBTCDtiWbsPehrH+5H1zjVeDH/9frc8u"
    b"wTpQo3Muv+q0FC+Oaxw5dVnLOvx8kkoIQpc2kqnk9/Lnpd+f0BhTg17l+XdIjzDW3za+p02dAcXOqZ9vyKimxc2LZpMs194c9Hg39x9h5rpfatU9"
    b"LOAnUEK75m9grI/Ih2t77VDCkXqg45ZREbgjDwgQs1edUo148REXvxiUhvVWI1nEW+qNOg6gz1e0MF6fmm5Wx9xPwiemkiBrtNVjReyZlS4ELAPQ"
    b"S/f2Pwu5PROnMyrRdZL5ajWALAm94czNgKFFPkPYm8PsD6YS5FW8XNfnC2WKKmc79xXsCYSHQG9rrJI8TW7Sx4ABbpkpgcrS8HFHcwquGFJ+kDI6"
    b"1RfHovynazgzcVJC6vPW4YXaLDX3LSksTTUVytUOtDHYYkQT55R2pxJays2HkYcYO+wBgE7Ht5M2/3+m72Bi5GMxbVPa1VeO5fYyXxH3nIsfnOMY"
    b"ZHD5HE2aNOpY1XAcSJT2EzZILZfOo7CoqE3yqJKvo+uoOQ0VqOW5je0/fQq5xXorxyhTYRbGCiHhjNda8cPnXXmu2qjsIa3f1OpSAyasItzeH/zQ"
    b"NoOWdDAzfHTaLBE5z8DEi/HzrFVv6ZGEEdjNLUNdFB509DvDYRb32jum1ckhBkpb1dlNN9uKyFyyQy2LyCrpWj+mwbhg0D4Dc9NLTAJHujowZIhK"
    b"F4xVT7KK+pYTHEf1xzeSY35r3VBGL2ksPOn5shCSDVnjn8LN0p4FHYw340YppbIamACA/g9rsnS3zweD9Mv8+RKZiKc0IRHoxD44Gu2Q5v+vvZnc"
    b"8zXHj0ulLQS+hM3W9QfaVrJyFiBB71RMg/FrYHNQmdHq6mwNY8rJonNiUnO7xgkbh5wo6wax9TDYBCv6KdDpoQQvGwOF0a4qzn5kn7LFAruUfywL"
    b"fBKyExJ1NvsAtLEh/y3+dw4oXHpq+qQtm7OYGuRbqwecfBrAFGzrlM3GuZe+oX8aLPLODCRitm4L6095pPJdp0iaHvaqYhn/JyPRyhEedmGjuRY2"
    b"KT8tJxqpNAiIPPu1rnqLcgM8X83LBuM5GbHH15sJBFIb9iNQg89jmaw6JioMG0p5EJ2IrZfxYccgllpLs+18c5/QecxkGiVXYj/TulcNXRYtslYr"
    b"pVNvGoJaGxQV/NYb4oijJxmx+ybTuV930BnfD8S6XvyNhxqNxChPCmF/R5KnS5QG9O4e2cKNLwHBaal1VHcu8GW3lxT6MEvwMrWXXnYzFn2auSIn"
    b"dC47xYmyI0kTROTl47h4UL8bty+aaknE/T/lphSViwsgTHHFQQ1TbHAbENPztNzqtGgZhWZuaaQwXr02d+yD6fo9mkLI7obZLMv+AFFKgkDiwnz8"
    b"Kk3E4baSEXYh8Vj/qk0zaHdQEUTOI99HFkvmdTv5DaKiKrMphpA78mRa/3wDhMw+JNAoqpVNZMNJEm8kJwQynL1guujYRUjzAFEh+Ag3vqdM0D2a"
    b"HppkTUqLaFBXoXT0dZK8A94xtePPd6rRD5+pjxW5dSbbTUvG2/PVEK6dPsz7W4v1r+uavtZvlMQZ8CJ+WoHrDbP8PvJK7dxPjs9ISZM+y76N0c3z"
    b"k+H1D4XdUanRcur44vlZm52Z37bahPaFKPJyIOgj2kgdQeK3alzVcHRLKC/hvB5H0fbR6gMlV1zdoQJl6hKDd26SQXBMpbEHMUz67YRFsaze7YUl"
    b"b6KaM8dCFkkiuIei/OheJrOh0Pqvmgz7E81lVqaZNp+nBeH4cUP3yefQ0QnUWqdfBwep3d2Fz5IMu8mHzwq1ub0s99QzSxo4Q+Y/XN8Z2IRFShxO"
    b"YX9o6Jf8dA1W6/K0wodAfATqBoi3VtyP9EwG/6EW0kf1G9GUDlSqWZd1ZPx22hG/4UqTRdS7tytQCx5ql1RgTv/QX//xKWT+BeOyLak4dKdLcipi"
    b"1xukwL9NMb1FetWktmGw6sbCxJHYyBzAvVaNJ9BnRYLsJ2ZHmShQr64cABjzE5VmLc7R3FuCbHNjg8RcjVFUX8N6/o1tRgzSD8tcC8ro6nIqBNbW"
    b"qNeI1q5yu5l+3tYUYgbgiPZCNcEuZayYknBHivGMB1byhKrvcmb1jbZ/IpW1kYMNEJkaKRgFiE51DM5DDn2zt77GOZXlJhGUIzhHHxe9F9XBrJ9Y"
    b"fyzcTX3p8ovzpNBI6BBWDn/BlNV9D+2esSOfe2wR1YeMGpCd7+YTNeYvHQn4whCphx/IneddTEH9tDAc+CF2m9z+VbQBTYQKtPlBd0t2FfenkyCd"
    b"qV99zZp95RUGOgICSavc45nGhJef9y15ffh92na9NMWPlioD/dtY8fsSJiShsc3oHuFB9Wc2LOTlZxS1a9mEEhiv3HhzYxl2E8RkIlcsxuIAwvX0"
    b"XwWCf2GjM6m7bJThOm2Q08kP/mWD72D49KpadcO/T8ToVoZkTmBRqgLJcd/4UUnRKc6O00Z180ruGcIIvt9hO/OSpftl/w/ZMe9c78L2yiPjRUeh"
    b"7NcIvA3iwgrnU899eusXvgxKEhrUacEbD6loZh8IzLARf+5mNEeC22FSJ9Q6pazliAyrstsbto+o8Tza3qibaqELbJOE3/V+CiVaNJE6H6P87MBl"
    b"UJ9LPMS6cHX6tndLzJa29lbDdlm+SQSavsmAPb6WBOc5Y6qZFDl+LYvO73OnEW9uERK8XFG662Nb3W3E+sFamEVr2+XuNjs+pN4bPkTA+gW9Yw/Y"
    b"l9i6t/Iqm0mlBF6grZwzru9hqWV4OwDb+ZMEX1k1BhHfbwAf7Z+gturUVaLgkBFPThY3d8zz0rfLD8kS6HFwdTL/Vq/6hiUvF1E9Lmph6i02htW9"
    b"SerYoUzl1R1M4qg55l8j7iC/BtLOqR01TmK4RujF8IKPKSNlMAN1oeUEMObGUQacDv0foxTfZtpFsz2PLXiKthu9yAmWXNIvLK5cwQLUcDUx/UdM"
    b"z9FmJcc7Si7+DfzZ7Er9IQrQIOa78CcuWSzKL+HhW2iwAynKbd2O9HHjgxC6YLkGO+2hd8CpwboPF6pVPektKj9lKWbjqbOiPBoGd7LmJLjlvZI3"
    b"eJ6cqkTwEmA7vQxWlv+w1ihRuNdqc+drUzldaU/rbVcyH8s/GBzmlsIEz6YbPk+NidQ1gqAkatZax/GiGqCRA118Q2PrPt94p4+kj7lNHPh2tCU/"
    b"0oTkVom+z4kwoG0lIs+fXK9LUNmAHOfGYPoPvcUb0nftBbWJQj6Bp8SLtybF+N5+jxuERgfgqXWdjnkKsr6K8NJsi5sQrBT0qqncafNIxT0kQ7J+"
    b"wpf1EBUf6Zc8HJaIG1D03FlT0fgiNF9+Eao0wglTSSSTjtRmT5C4E8zVJFn7WQ6Pjebga/Dm1+MKRzJXuVhX19jvTWvrGvFem+22bdEvunvjU6qW"
    b"3/y4l67Vr+LELxG2u8abgapBbNDr3HUmaVCLJNJuh3udTxmtT1tv9LwJ+EeKZg+DvIEiWTeSL0PfQ474JkUUaJsf+E5jdNMoSgRd4pla9g8LPtRt"
    b"YsV8ejYzBdvd/G5FTEaN71v2Z7ev/T6pXOP3QtQz9qYb3T1NXiA8z3dIbJIA3r2cRoCxe5Px1B1YPjIzyGPdD3E4R8rzwWp0EShl1e+mFNayZf1D"
    b"VCqkfCpOH9YW/Dlim1B6NF8qHyqqxPQzmvlbraUHZj5Tv6MdE+dhNFkis86ulHZn5hZqhgqemgyUZd2rqH3Qvasi9DNxxoRLZoI4VteHNt5+FpG3"
    b"MY5Vrwt+xxZfWIRsHlZ45ePX/j6Hbu/xoY8ByKOzv0uhQssFmEWTzuGwqGpRVtieWiMdc2Kbo1i0X/Ra4otMzH5VBRkoiq8GS6SVG+w3gk0K7fWo"
    b"AB53C2LO00tKDLj2NHYqnie3/zAzI6P16oHgB9LmfOco+1NFSxS0Urpf3Ix6jL1MICvwqXbzxahmezmrU9vnmObqemPmwMcZJHPiC95vZbexSYXw"
    b"igy2rPDLSJQKVF5BxktA3W30pvq+77YtX9MJre1VTOFNN133KS8A87/GMQKN3xrNHvjnEfbsRR3hs4BFilWwnHFsvPJ62TtLOouiyGMK0XFaXh3J"
    b"/PJ8cV0L4u+y1LNexOCP1gLQ/Izggx9ib2B3sMSqOB5VsEncw/hCkRcHHQ/fqJheUrA7pzwCJGSfx5r1HzefGMxw4BOTDYs1q+6W9dT/AA/5CBCU"
    b"w18d1+6pnGeBF2FXDqkWI4WDUu0vGc84RPNgQoOyj0EkIYLqrkGU8NubZRk5+UfJZ9tjMBRwaLnuXU2J4rOxZL5Ev30FsZCq5EK25BefQu/66WVH"
    b"5hH2YYw0kGc17KwOQORgf/rrYD4IjWbpCbVYXDJznHzvUZtcVFsCMHHt/Ad7faFnINAOG/IxTIlcuFPdAW2y0A4hQ+tb/xH3pk2OI1li4Pf8FazM"
    b"7YqI5oWTR0RF1pLB+2YweNamxkAAJBEELwA8I8OsZ2Yl7dqMzaxksyYzrUmzY1rTl/3SGk1pZro13Wb6BZl/Qb9kn7sDIACCEVHdvbtdnZmgw4/n"
    b"z9/tzx2TpHpQo1Jnd2dEQbUsqMrgHmzo/uT+sbNdd7n6Um92wKQr9saNUWs+jz2sCkx10ikXGpvMWl/vuvnFvrzMrrrrbqnN6INMc5Cp5CdlsXhX"
    b"GtxraZ3tTMGZXlfv+W492uU2WzB1gt3WrtEo0yt+FN/vW+3BQQ8y2/G09biJNbazVqzV7kgpCUyy+8k0Q3NNISdVCrv4qpQVuXleq6lMviiWC7HY"
    b"YjQf99b0/bpOpbO0NKSHSfWOT94VFoehKrSn9bs6rRQHbV3LtHo5rbjZPIL1Mlo30/tmsriobLjKPn+op4bGsFnozR+D1bpeu9scBCkXjLU3vVq1"
    b"nJg26V7eKMSiWjvXyEUNKt2goj2+dyi31S4lHNrgJixX7UFnlxPT/Q6r5Wd0J93L1xXgkPKsdIgLeXbGZ8bL8ZIfrlq5RCHIphObbjIXG9WKq1Wz"
    b"vQPAJoNOXti2Y9NEjTV6CbZJNcqDNDWP1+lZimrNc9lN/Z6VY91pub7sF+pj4YEHMVrbpQ6JfUuXsjQXfRg3g9HKup+R9VFl0Ur3DDolZo1Mup67"
    b"l+/okbjOxvqPh8dq5+HhftDLCwO1Ppnri3GUTZYHUTDV5mLlrn8PHN6oV0WpPKaZ7r4wmnYamXwznVpQ/cK0p5bEHUqkbecNrX3XGW2isWBB7Esy"
    b"k6tyg2F+zSRGj9NBjT6U6oMlp84ZvpaYC5SRGomHTmK33TxOF1w7KaRUtRIrl2erezAkerWSml0MuMxSq1OTdPKwyo24DWso951Wc9CtjYUZPRk0"
    b"urNdTS20Jo+7tUHPOoP+mlKym2VKLWRXRWbFNCrlYXDU5B+ynJapNmvrQY6edTdyh50kc6v75kRqJydj4W61mt3vt7PHbLpZnnUOtXolJmyi96nh"
    b"bjNZHYzu5pG9j86rD9VKdKg0Bu32nE5Xcs37zrCe7fT1VnXYyifKXY6b15K9x8TdXXBdLdCdYKozejBAWFFUN03vt4stcy+K5cfWlMl0FK3dYMYS"
    b"mIX9zCTX3nPBciIarw4ejUKlugrGtVYt+6Cr2cf0NC9puVw03i1UC7V+vbHNcJOWUpmWeo3euNUuDYBKU/R4sC5o4lDhl/FYLyZFg/H7wWQpTeps"
    b"v07R0UO+wu9Uql5+qOdWtU6qKUuz1gFINismtTHf2k654Dq9rMq72nBzYIS7cl7P3zW67GjQFYuPIKWFgzSv6I1NWxuo2X1c3vOcUTUGxaG6rQmD"
    b"YF8Cqz62ii70RalTpUfB3n0vl1fym9kyP6qt6s1qsTgZ7Mpxereb8/RgRBWXmQG3Hq8qmTw/nc66w1h62SlqcXrG1nqJ++HhoVbfRueUMRU7j7li"
    b"k78bqoV8p3vfVpusvir0WSHGG/H0dtYpP7S1eC2R66jLe0EsT5p8MHhItIpRLit2N3VaX1BzIbfq6GxDvh+vGo90W+F1uq8zEyHfHLLzYq+yzwnF"
    b"HKNz6WiHa7dzIImUaXSyf1wWy5K0GaQb6VZc60pFRuelZavSnWn59Wy43Cv9fL8+XA3mcYbdlVuZxt0gITHteXqdiseVeSu6zOkgzrmhTk8e86V6"
    b"QyvUBsagkM7x7fwozrLicpxbN8ZyPrYeHu7XqyorR7MP436/We1QxqydohPF+soQmuuHXre6fqxP17tWdj0cNRpzYI24nNwf9AnYjnpFrUR7U1kz"
    b"wGS+W8xma7rSjHNMn+XH3U1hMtYEZap39tvHoHSnck2J61UGvcF+NSs1l7TBrLKLEvvAJWMzbUsPlObjnotF9+tOVa+Nd4/KcNmN0Zv0Y9aQipze"
    b"pnfzUXyT1uq1x2YnOYkl18H7IZXrVFV28sDHaouqUGnGFtVqcyRlBtkO3aNT7VxG7/bHxjhYSjzwww7XLDAz6kHkRCUxYuvL/ONjtpztggM7yGrl"
    b"KEP3xEY9NXrghDutl5vlYvthDHTLssPdl1fTfKay6WRT6bwyU2W+z+javvlYb7eH2jY7ai8nu+qws6u1lptVftBLarFtZ6QNlF2NGzyW6dYBfTwh"
    b"0ctt9VyqpGfXWjMpS/R6yOxyypRrcuuawG+0dH68yI/Z6eR+DwJtwekHfV/OxrTZTkgoyeoiMVGai6E0jB3qbW6TWw/S68GswKqp4WCRnq4rajd7"
    b"t0hWR5T0qEsbvc4xtdWgM2PTq9Ii0Wsb1elmLmbKd9NNdxNNGPtajzsMasKKz5UZubgqdlJzbV6eg9OgSYkKPUvnyo+D7K417mfSlYwR68ZHXJmf"
    b"iuMtb0xmd73D4zyani3Y2d2+HozPY1ExPRVmq8eHeXzB9nvLeJCl+KkGzL5e6drdHlRFsSgclqX0/DGZY2bZVLOT39Vn8rzdm6vVZJ2LJZhcJt3l"
    b"S2qhLt9tcgdaWTd2wWJsWskZnTEn1R/2j/FsuZuVJlshE9UX7bg0LxuHQ1LbP5R4dTqLG2Nlmlxk7tLZ/nTWuquts1N2W8sOh0KwqBc7E6a8y+ig"
    b"oOhiLStLj63VAzubVErtZq+QhSWtN9D+y0osdJrVygHURrpXWCXVYFPv07FROjegqqtKfZXLaqqYXwyLGSldb6V63FpJx5dFvZvQxzPg8G5wQlVG"
    b"Wp1JVUr3g0ZVH2rr5WSUV/PJaVNhlElssKBirX1/qKbZ2KQ7zSqCUu1sE4+5CRcPGvVOXX9cJqbVTKk2aGTqkxjfay0oOiFMd6u8nN2xvehsq6n9"
    b"4XxR0CbTZn89LnCbQ1ReNafGQFcfU8vkJp2ZqdnWLl9t75l6c9JU55XmbkLHHuLsY0nqPcaVtVaql8Rl/SFX2emJbb0w6TDlu7LUnTX0bbkZUxm9"
    b"3VlJvcRWzTPjbE/KKA0j8/A4EHrzTK6eX8zGVKeYVR67tWEmk4610EeE0+MgVawk+4/qZvwgJrREtp4NyusR1Y/1pfS2Nm3AujTY4GSQTFZSXCIX"
    b"Wz3Oao+VvZBcPRbzc2bW6tfWajtV4uhaon2YVpYVQS3nkxzVqLbqpUYhG59HVT6tDZep7EIvroTksPIAi/l42Dan8UaDQnuRuZRRHon3Bih/kVnc"
    b"RRd9ad5vUpvB5hDvjRZ5OrhqJXcakMGyG5Xb8W1lpq20vhCsNCVh0e1PH6uxaeaxPcysppWDqkv30alIrRhJ1VajhhCj0kK2kZO4YSE4nnfVjD6O"
    b"0v1JIlgqjYKx9CbbYZr1fLFbrMOylKTEhoV58ZviKB5cJLm2NJ7mt7toNwl+5LjfVqRSvtsZrOJlXdsojfZ8N2q1N51ELPc4ysW1KkvdZ3raqDhb"
    b"CK38NivV9Xy6XOoZ0Z6ynmuDLMe0QW0K8l15Hc8n9/P89P6uVS6yPTBkpSLVFeZMv1VlH5ZgbAgrSh/k7gymx9aCj5u7Oq+s+vPWcDuRmWowVe7T"
    b"xYk0WA27SU7pC9tk4l7YcYv9oXW/Ss2rj1ouX5Lz5c3dodmqxluPq2C+8hhc7CvMzKir64laWsey/KGkRueK0lfTgtTuzB9Ld6W5lFolG/fMXaJd"
    b"V4vbdmvK7lq5GLe6S2hNflTkp608K/bj9F1seH8nNHq5RIyqG8J2OYrOHtOSnCv396NgUKP5/iAvzTpJ6ZDls834MDXPZ/gULVW1GM2welAZtxuc"
    b"AiKjW5iMZnRjPTTu+NF+q9+Nx4d1paKudsPKJsjFa2xrVJrcbR/32zanRaeLIWiz8v4uv+rMBvWaktjEkkVhvVEHsVYuJadnM6Hz0KiV130u14xN"
    b"lsUExw8S02Urta7WYqXMQ3eVfKh2+rWULKb1Xm3YPxyCzei+Pm0Eu/FB+nGXTN2n9IIx3XANLd0fimUxcRATw3ViU48ngtueHp/lesME4ru5Agq1"
    b"0uM0qpAdPy7vh4OeMtgeEgV1lKUfOPpQ0I2+ONaH477S0ju8Mu20N4tES2zReyn5EFR383amsWhO20r08Z4dqRlhk9sU78u18eQ+sVGCYjcht2K5"
    b"WXKw0XZlOjfKFY1GhUvU9aIx7TDRYL44i9XK80OLLmwad8v2fLqfUqXhKp7jKg+DcTtbXSQpdpArdpvyY6en1fj0XG3Wm8a0a7BdNRiclu6yq1Wp"
    b"39n2hbv5LliaFBrRB3aczFVz7Ul7WE0u1x0NvPFeczRortXyLjes5JlZfDsYjzm6vt6xzWk6kcyBIpEkZrhhV/thvTDl01y33gI6yG5TG7XfadVG"
    b"vFGnymInDyhpLzft4Uqg2NLhscUHZb5QyWdnm8qoWm/kqPXdpj4farpUrxYrd8uOmlcma0W+C3bS4/K2F9/vpsHKZtoADdkslydFQdJqbWFZi2s7"
    b"EOKxh3UbgIiNt4t5MtNsp8bUeN3sNCnpoTsGV385zWm9RbEwX3D8PK1GV93erMXSUSGRKaILqhPJXYFK9OJqfDgQWXH2MIgW56veXVEwKu3M492s"
    b"xo8aKjcrTYJ8Su7le+xolkoW7/pSMtqmi9JyUAW7oKF2imB7TBhNoRvp0kCrLVejOpXQ44UHfUSv64198WGUjDWGzHi+mi2n/fy6sxJiaar+IO5y"
    b"K6GbW+1y7SSbKC6NTH/BUZPqndRfPHaync6u/lBaLXKDYGUy4gVmteyVtWDjvv04uZ+w9Wle69KHssZ0Jhu9ytxzhbaqdcd0qyzUyt3cRh3N1UZv"
    b"M8kc6vw8K5Wb2Xh1Wy5wg+CDnjcm3CJXLpRW48OiLM4XdJCZskF2NzCG+5mQMR6Do3iW0Wp09aHfynYyu4R2ODzGZOqe0cuVrvDQFvRtLNO6z8cf"
    b"7jZgfGfFkVjqN9V1vsAZ3NpI8J2dlkefT1FLncScr9zverIhLndMLrHvrGePzal2z6plEHWH8ZIWxWG2dTemuEKNBzc5ttvfVyaT6XpRHqaMbD0/"
    b"3aN7PAV2OxkGp0UG3L4Ws9guVGFeKUaDlUprv26X9HImmE4Hx3Rvth0ZYjultmuGMWRUTqvFpuOKNOzJDyOtVHksU9GY3lwbjS0l90DYttrTSrz5"
    b"UGvGl+BEJUfT2v14EF1F8/fVu/2osV9Vx1NuKbVGK7ppaBlKahqDXjZ1SOtcqbXIrIoH+Z7SJ6Xufhm/O2T3cimfzBT0vsROmA0n89RMbSZVo9cK"
    b"DvP6dLKQNEYSio1EqtxWHtneQ6rZ7jT7nUz9IbrMNCu7tK6nDCU1T4lqm2odEvV9tNgvj/TsA3OPMtkS7AA4I1dU6ollvHjXmfaqg6kqJgUulxHX"
    b"ne46KyfG6dW9URiA5VQfz9j4Wm8rydQuX4ryi/mD2ontKqMGV7srUdF9K5Gs9obaYZTvBptseT81yoP04FB9mHUb3IHapCq5zrgnFh+aGWYgjanH"
    b"wlKeMV12nn/UREOSxVIqnlUOM7qnxIf6IJahR2JibVQa8Y2yayttDt2S05Y21fk2+7juHlCmWL87aigZMKqifL3ej60EOs1tMnSJEqjumq/IGyqT"
    b"TWYXVLzd7ssdIz8czu7q5X6tNlUHoKCHuX7sLlFIUonMcDxsdehMqcEWpdzdqkaX2FrRqOxbi/2wUFXrA07PTyaTHfqsZTpX56ap3CovTJa1/tqo"
    b"jhfju06rrveCy8RyUk11F2wXhEZeU7JyQ2wE47lufxflS6kom2LWhWosOx3XZsvH1r76UL5L6bvCnj6wi9pd8VDNgEt6KFLV/p6tFUqJVXoa1Ix2"
    b"KT3d7dSH7l12n8sPSlX9fk1nmovgmjPWua6x1PaDXGIjNzYFfhoDG28WWxeZaHYfo4v7kXrIJumx0akug6uEanBMeW9UU2leKxhMor47jHb3xVx2"
    b"FnxQe4f9pNJLtVPNSSUhx6hlrbpp9kHspBe1RrS+PLRGqc0sP2l3DsxqF9dih8F+vW0li71ytd5DN2pndHnDZxO9BV0zRrHNpJTKjFWm3qgE+xUt"
    b"us/LSUnYgozppZLjcbPYSiWDckfUd1SXltepxCE6qkd3ar1YZ6laIi839TvmcD8Qd3fr+doQmVRvHuMfk9l+pTHV5cKeEWb7mjadPmY70/tBpyOP"
    b"tE491+xs7x9WoM473D4vTrbDwja+GugVOlhbDRkqQ8WETWVZTa9i5flkmMgNp91Ool1JDGd7Qc6UtVL6fjfOMPweHVoerKjCQ4Etq43sobdr9fa5"
    b"SXLbitbpx8VjPtobdRrxKqdMy1WG2tCZUZB7FDPZugjugbDZTTPyotwt7vhpvDCd8NOMQA0nS+r+vj5ZbY0gs14Vkw1xzfGpXIKvLHfqcCJRDSad"
    b"7KTiVU0vF4z2NEZPdpMe8OHgQaa0x/hwfzg0eus2uFkbofXQENCx5XJMjT0O5oeHcbFXYkoZrTASe4+xSjADhqGQnhmlzCr20I7pGUpcN9bZ8k6n"
    b"kqXKZlSZ7edNepraFzpxGijM2DHCpDDIVoTSfiOVM/pqFtS42TRfSCliWp6JsRbDF/py8yG/0+S1WG+qFMVl19Xhw316TG21+mSjpnvLempcaRVS"
    b"u06hkFEK5WyTz83m3cJ21xo1k40sV0h3gsnGhOpNRq35Jt/p6PepxfywzWQVsbR8bK6FcZ/qT6vdSqnX6nWlYaECdu5sX1bvFtX1sjRuPNJ36VZc"
    b"ailTZaMV0806eN9FYJnS8G666uvF1oZXJCGJImx9Zr/Ls/NdujTMGCODDh7K4n7A89x20C8M18txhzG4pWCAPVEAk7M44e/U5aSr9+P6ojcaJAVx"
    b"lhVa6iM9C7JqJbjopg0lzlZoo3OgH+eKuugas/t87m7ZrS9ze1XoTnQmnqtkEpttnJdW4iavByu5daKUfKjsVr1VNTrnmPRK4HbCIVOpasMsLYP6"
    b"v18+iJNi6dDcFAvJ++1SYozOfVJrbmeZ+1ylDAZLd6gqy4bOz8H90viB/rhlhXGuNt8J2ZFxNx+vij2h2E0M7/Nqgp8nuWCBFUbZw6jULy8qTGk8"
    b"Lu5XtUJe4Fa7hxzLPGjSvBIFxziTza0e5uNFeyfnUve7oCCmpg1ezj8Wx0XlPt/JVrOdaumulWvlc6Xyar+aUkItvWD7y3qtlNb4qTI9TNPlarPU"
    b"DRbvW50V1R53e+JsVj/MqdJgNOEz+dbobtZsKtOWdt+qPEyX2Uqs0yqtO63ioKNky/X+7m4LKF/WVqt7QVjdd2Orezm/ur+fgZY9iKWtWChN1j2V"
    b"C47GuXSls6CFgTSheGm9AXEjjEbjaradfyjpu7wCaNwOakyhpebVSZUZ1mbDUWU8bd+3YuUuGGtKp70Tt8slnT8Mk+sMmwjWyol9v9+8eyxS6dhd"
    b"M7uvVev3yv2W7qf701a59vBQ4e76o3SxFntYpRbLcixX6Ldyajo3YKcKpWaL/by2S6vBVX/DjvO1Sa1519SGjBEd72oP+f1itmoxDbGEAlX3A7nV"
    b"7tPl9t20Xi5XD9N8PvuYW22HY35aZpfzAVMEl2mdWrTH+3pqUW8Vys3KuCi2W6XcrCHOS3fNRGZRKoml3Cr7cM9NlA613fK1Vrrb68i9eDDajIn3"
    b"s/uKYVCHrHSXqGz5Ua4fzEbbo/jjNrptjAuteXBCp7h5oltN6ttBZzVa7FPgmsyMtlicTEqxdSU1aSlFtVWZTIcdsTkojErz9ji/WM40o6vk0hxo"
    b"4N0m0ZpXtc5OluaJTn0Qb83qUcDgcD3Z17ubekXh1WB9e9eNKpNgPDYyhrxSuZ+I01ycXnC5+ba7pdqlhagkHjaHfL30IEULM2Wqv/mrFhz6qgXP"
    b"oM9K0HcJKgx/pfDnJ2j0CQsmk6XCTAZ/dSIV46hwKpbEX6DIMtkw/JV7fvcu+vNABX1QIrAUVNkwZB0NGjAmcmA7WajwtzKXFttQQJmL6lpS5uOA"
    b"pAjqYqwHhLkEpYJoKBs5IC7mhrZQ9Ujg59F319piYTy9g0J1oYV1cSLP5OvFXN0HVDTUjSCK8twI49fXG0G7DIdJ0dXNu0A4vBSWsnb9YTQa3YTD"
    b"Q2NuyDvD+rkVtPn1h3icjzMx8+dwDC+HI14WcGtlPr3+wCSYGMtABX0xgrYxYJOYBD9na0OW4Hcyxsc5+K0qc/n6gzSSRJmHnyP8UxbkhCzjznDf"
    b"8VFsJCBQBA2PJIxE+GUocwQVO6JHCBJpIcK4sixLIxb/hJdSQmJlCndE5geQUzyXQJCQAub6Ay9xXDyJYBE2BJyhKCQkHtdBuMW9xkeoQFtsYcjE"
    b"iB8NCaY0ZSZo++sPXIyjOYQfwDWCI8bzDJ6gMteXsmjAzFQVOpJkYUTQpIuwXGrYmKxnQxiSh0lRqD1Zx7AsAYF9SPIJKTki9ScC0ME1FWDiy10g"
    b"HoO/wiwDf39gkyzL8TwfogI8/KYT6FUSv4mzNCuxCPK1ch0WlktVDut73ZBnoTTMdVoVxBb+mYNhQ8dvn8CjPF7IgXbxfUgX5npYlzVlhJFuQBfQ"
    b"maMCbhIi3cIrZwP08ZNrGmCN0hGOCRBSWytX5rdV9nOgc13Rr+eLuXzjJEeA7epmKIjTsbZYzyWzdDi+evdMqPsH9HEVcxFvx5oszz89HamPYmQm"
    b"aVMfN4px/PBIfXwiJsQYm/pEAejPQX00rFLcpj55BPTH2tQHKz9K2NQnx0aMPLSpD6hYxnSMqU+kpKEou6iP5YD+hk7qYxK8zIlO6kvGhpIwdFCf"
    b"xMlDSbapjwb649zUx8ixJM8dqY8dxmleOKE+aTSi5YQP9SW5oSAIJ9QXoxNyXPDF+AJLQAfKWZZJ0KMjw4t8gosfUR5nYzTP2igHMzwuxmyUj1go"
    b"GB0ZXhrF5JGN8hEwPH9k+KEM722UjwBEyUa5LEjUMOZCeRJYA4sqG+UJiuNpyYlyKSbE4yMHykeCTItxG+VAAvLIjXIQYDRDH1GeTPICc4rykQgg"
    b"xXxQLjHCEMshN8qHbDzJib4oH6pr2U3jIjs80rjMj+K8g8ZjsUSCOtL4SJIxSk0aZ2VxFDsinAIJK9oIB2k7Gh1pPA6vHTQ+AhGWsBA+HCHqdCGc"
    b"i8ekpOhEOBvjpYRLwialIfzfSeMxGGZoI5wFGpfdCGfFGJuQjwjnYrFhMuFD46AARD8al4dEqHtoPJEQhhQg/OdPw8UurCsHULHXw4UmyVoYSp4n"
    b"xkwNDRfS/gngGCvza+pmpszDW0UyJubzxP4i1M9uwlt5OFUAGizgZrCIE9ShMDdAayuCLkvPuDOHbNMEpNHDY/QvIOxSVsHI1uWAYAQS/M8CNP+z"
    b"0AeZgYmNAlTIAMbTl4IGFQM8/7Or0Aut0QeqoC1owaEc87aNQVukaZPy6PndcG0Yi3lImS/XRkhfzxDK8WexrpX5BCS5YQpn89ezWd+qKa41Hd4u"
    b"FwpSBebbJ4JEwJFjrkjQm++vJUUXhqosWc0leSSsVavz69FCXOvhjaIrUMkaylOKAfaUGZq74GmxNjDVIWWpL1RFCrhNHvN9GGw8XTZQtWd9M36y"
    b"vuk1VIHub0aqvCPQT+jQhAlN2NAyNFLGa022CcOLFosWDGEZngCJYOPLtLoca2Hhy1isxQnmCJj9TJgry7UqoB8nCFssBVEx9tcRLvGM7FH3Ui02"
    b"sjZSF9vwVhOWQHn7LZTLzxE0hSc8D/o5omtPy4Wu4LGEIaAFxMYNsBIgQFgbixtC3/Ryd2NRNzxaPV9PFEmS5zcikBpYi1ARt7zkqZ9d3WwnigFW"
    b"BoCIvpuGYHh+9wNp8MlGKsLkN8psudAMYI3niCI+mSMmHEOiZ8zW2D7QgW2n8jVQC8LaHUKjWWZyIx2J8VYJWlERpo/Jzln4CERKSgEJ+9kQbGYf"
    b"TFjsbUJCeaf+HBnCAkrgDcxNwJnkEXD0/PwuogN9yU9H6bCZ3Bx/SPDLITyoGws1Y02RbtBfYbCnoASQCUJRv4bKM2F3SYXokXYVwIv0uNYNZbQP"
    b"A8Jn+jWiZlm7ATEznruLxoAIGi3gUpCQC3EtqsJseUkDqYe4SGIzCfHccncVMItjuJjZbENx6lgMixGiI3GozKBSmB9xTcz5A3iXSAKGaIZD762p"
    b"2uXxBBrDniYixHOSlMLsFpYUTSbcADyzns1P6M/PQLwxxQ7t4Xa09tbLMBKWa/2aAXv5Bot9YlyTmuQHmiCowycXvC/h1gF/jHHgGix2Bg9jqhRg"
    b"5dkJdCMC3cl8BO3KIXreRRC3g2yZmkhn2SPRsbQ9ypsmj+jVRXPwJMruyZ0AhEyCK5eljswPy55XDvI1jUDCnqyGhQBCQRiBhmWsRf+uTynGrc8o"
    b"ko8tKgagWYTJgr8yF2bm9xlJ5zFvRxH6ZLAIxfDyzDVCLM4/R4B4dCCmUMRYwAikV5iDAgIoPF/PQHaK14YwBKGrod+63cIJAFpKV88MZa80ixyz"
    b"VxfBH6XutUHT9JGjEeD6yULzwnNa07VC2CK8eo7gQUMIq+coiH2dJMxunn4CoYFWOJ01jjFcHZnE7Dfg0AQxhyaA52cbcnf3NPUayv3iHP7LYI8R"
    b"OJXvvEO+8wgc0nqChFIoYqpo/OvppHNi5tqIcQJk2sR+UDJYyC5gxieyETjIJZj85SWWTUmHLGJABAcYHCWIYRVlLJbnJRzuVAb1aekZZDojGx+T"
    b"WngoG1vwu8koaLGOgioi7+UhaK2nUzp0igrKy0xxysPdrJe7IzQDvI0iUmFsQqEI3fV6CcQkgnGNlO5irYnym8Q2Mi88PWFDwzsk+IuWPCFw06dC"
    b"4Nkc2EnAnIOA0bMPHUIzVdAnfniyjbw4A9OagB+JUPM2fYQQS6zSMKwwEidgtjrEBtHoiBBCTIQDRc9i3eyRrOypaOW9M+dh5hZsAWsM81u6FmOR"
    b"kBHMVQSWMOwZKHM83rmJeInOLD6aDAzl1rr4t0XpSBLwp8qC9xG0Ly0sb2qml/TE27Wkn0h3KKOjRH9RnDmnzDmZ21I//rIWiAhsaUAhGBWhiL4V"
    b"DPCkdTc9mVzxbNb8PZcK9fYCQD/FWHFZryjA6TW52KR7JVnPSvIc/5posQwHv1Ui+HhBO52uttUI+jAuf0D0E15qsq7L0q2hreVPV+eUBcjNFzWF"
    b"vZA+nYbOv3qbbjpdjZf0k9N4JoL/7PAYd7467qU2RGKcI6AzKhMoFnz6pxccKqIfvT6VJRWRW8TwEe5nIZbCrgyWqUiaOGlfNwTNsJSxS0E7vJrn"
    b"iKrohihoYHiZgSqw35xuzx+CORJuNwY8DiL9Ah9YjhlyDMWf+q8WXE9kTrqsjmBKmgxS4Q2mBcgtFIogIbYn8g/IlfB4jViKhBD8UGODgWugX2aU"
    b"bihPhI0Cq4lkiKDMb459EkyhOJqj0MUYCCcBl6xzgnd9bQVi7OahiCTDKCoKxfm8Nnk8fmTxOBKKL/dJAo2v9EwqnRK0r3f6gmFriXQMkiWSUPzR"
    b"7MKSadQNrhEmLHE9UnayRGwevOzXqjwyPGIT1DSJsZrdcgwpUxciKCoTM3FSpsmzhWGNn+CtQlUGW8yGyqwL/GJXpXGn74zJMfQCGkSc7m+QuULd"
    b"HMLKXALqYc7pVkvqeygfh6ECVAA5nC6G8ejXMw6sqSu4JOWjG2ikG45OfZJMIGAG7zz1rVjccVyrxKuEnAP7BlvtMdG+H+VdvGcbBFO++4pp3EiS"
    b"xYWGA4rXgE5ZQ5CQN/ZPKwaKyMDuGCxbzUBhWs/+3EmN62thZGAQiBnw/r0ZR3O4TrzDxTStChJgNQmdELkrxmeStCkwA4A0pP/x34AO23THT0i6"
    b"9y9pFLXSFojgLsM0y0vy+MqyhxHSsEHshR4YVxetKfh2G2Yc/XK4V6y8ZGQAP7koKEH5ueDGhOzoGJNboFSw+1RZ+hRylAobEB2IYT89OdbZ9Lzf"
    b"GdKT0wRKvjGqZGEe2YpAIcBngmr2PANloMrPBpJWAUO7Bl/EAOZXVClgWD6+1TkFAOCtC3e4/matI7oHnhcN4j5ZQs/7wmyPxsGkig2jiLnUVx/R"
    b"gH6mkN9e2FxefApYvVldPB1zD1jOkVwgS6IsHAe3qrsHDLup+7ildOWzL+3Ey6kmekY5HW3EUktQZAbO5RitVRUoZ4u2ZUYaifELaiDTKEYCqcBS"
    b"l9fSIgyomqG9mcUcwAxsF2tYBljvgBAgShfndpzM2pagIHcFZMrZ0pM6nTRYVEi0izJSYUMZKFx2suu5LQEKZCoyuK2ew/SNudkTljfQ1tzBP1k/"
    b"FyId6++7QWMJnzDRDaguWXRzqE9nW1rkJR1nZ3OKS2JaMSxcDVn2VhTM4aoj1XTz+zk+p0viz3dHOAJ4J+vslgx141Dxzu1Ge0/SihaA3HFtxtlL"
    b"Rp+Mdm4Dzm9pnyOgZS3l7bCL8POrUWTThsEi2ymfnFuxJ1HDFxzH0y00BJ7TO3NENfGza5+IibCnyMC/ZSmIJ+rjfeH3PnFDs9xZ1bJBz+H77Bgv"
    b"RYhPu3OxAunzd9jqfBcBsYTD7O4NT+9eC+Yiu5DsMiu6X+zZYWtxJxEYhn9LvJ5P8Cdil6jaPzik1xwFso1GkS2UpOTIUfIxAVHs0SdU5wi1YWMZ"
    b"xsYy6ETyOEZk8Xjsi+MxjIWXF+NPPqEHE4JABHQssgpJIhaNx3TmYfntEyBDfa2/NfaDfGP/7QpXYC2S8AZkeMoPcDK4k5UdxiONPQxShaiGKQg3"
    b"y5b6dCa8cFJ/JszXgqc6SmT0q2vqzU+h01cCMvs+vcXui8wWQwWl3rkxa4bKZ0tjb6srpH0C2PN7LdD7QtAted7FsfkSGN8RkBB2riyWtwQAjn7u"
    b"09lt3N/P3UcB4xkQlGHZER7MEQiw8W2HfZGTRP5Cc3RUCdh7Ej8Vsa7dDpBCOCeYcFQMcTJ1IjmcEdnYT9uV5U93T0EO+Iod1+wmjCOGzNCncpfx"
    b"kS/syT4pz1smBfY2XUMsQ0iayIHlk3e31zUSl/Dh63fWXqp+TKM6tZLOmON4V//4SpkJY/kka0pUNFGVQ6SFtDCuAkjkuHKekFvo7MieAZbGtlmP"
    b"lMoZV8pNZvwbuNSMgYNEnqNEHSenvH0f7wWx+4eOrSNqDnBmgN2EOqDPQLw+efZJfPSgV9Vb7YeEW0DkY94EbqG9ucAvKjh/i8HuHe2RSg6GZAhD"
    b"8ud1K2Xv7esfPTF9Pz7D40QM9MFY4+nlyLwyHy0wBR1FEmeLJLyLbdcIWJrWHZx6xlxmsQleD3C/7AVCid2OLW9rERN+tECy891aHiu6G++QKLiH"
    b"KO7JYco4mQL/9mOJY9OAlfb2Rpa4QRFoM+UDe482whhzyi+kXfBJX+vBC8sxAkvkmB5Gm/uOjS2iSOxm5zdvnZWMLUD+5IwnIfX2bJZjiUMEmx1F"
    b"CkRoXn82YfhhsZTnn8xuHNsCEXm3FMBXkwJevRdwdo2jUmYQik5QOAqFd4RkZJqc0I0HiR5Z/Ww3DEjGGzjc7D2BO2fNnUKzvXQU7aeGtZMZzyUo"
    b"DlVhPjVXymYfZAth9rl5OZeAxSYNylF+svMQbPfYzHlIvFFgn+RzOXeWLQYMJE0r45TvEBQ/TQTz3h0c1Ar9Qcnn8D+GD+BIAEpwwBE1IK+wM42H"
    b"caTxML9LZtdP1xtJ/11PN3yB86mdUNWUGE6t+Ma0FsbRPoC8+/n46TXH02PpONoD36GNm9lihA5OvcgyLO83aTNN3coDcibscNTvHU+yczpcO+D8"
    b"T7MsT7Jt0Jb4i5bcWV/dnq/Pzix54dY55hky311tq4Hdp2eT3S53BI3tSMrVHzDVylq68+kTmjzCqtmZwRTxNdhxwpCPvHprVpJfCgKMjhOAfNxi"
    b"Pxlk2S6iutBl6Qnvf6PDFbRbNPimEGMGo/C2HW798SQbjnME2PCzb24TaR1wpR4xWFCTM4wnW0rH/bWbY1Yxh0AJiYIqokTizTYQDiARd4W0ke22"
    b"JniUT+38jRKs3f7nH8JWTr6UMUxmdX2NBpK0xdJJSw5H5MZ6HzYzRIbqWrtEUwJ/C3fx1sTj2Bu3gFymFVamTgHF+NEPSj12gBMw8z7NCKpDlDNY"
    b"lJOK3nTdUz+U93dkcWtlPgfTzKn4XW88Pu4b5ZWPj0tZdgGPzRgMP5D2SNFmYVMlhCITZW54HV0fwa/JG0XeIlP2yWvPWpYYh0dxyW/qLc6mg5pZ"
    b"xkvMzpEDqvLk3iR+C014d/1d/Tl2Au1zPK4qxCV0B2JfNtBod04i4xkzghwTmIFfVA6vhYnOGJ6g7y63O4KMgxemRnd6NcyRrPA7F595FbCdAmtJ"
    b"Zjcn+Xrgx0MIL7lNdgKeGbCzSs4ZdD8tqdwl2ZyJ2Bb8sbekehOIAsrTmd2nN+R561t7rj4JXn7OtGev4mTGZ/YyaOI566KmLB0baSTjxWQEzkr4"
    b"dcXk35JdhpWTx2k2tJBpMphBTZNCkcH3/O5/nMlAZJeIiS3sJVEy2RPJ6LbpKGFHB5CEsXKpn4knY/svjpAmOVVktg8Tg9J0Ub25N8mET+oNEz/N"
    b"54nxPvk8cQyHmUxnuUV2aqjHSEbveY+FiqkaqTKHsuHRSD7YSTIEOdZwr6frvfGMlJ3S6hvtJvYFOtOEF8dRi2QnWC75VcAZ73ZHD7xBamdWKlK1"
    b"Dub5SVnpjgwtp3R/KYHp7BmV59OQwgs7LN66yD8i+ECAXz357PW8bRPu2Tfa4cDs63LzfAeujYCkzS8vN3AbFXT8XAs7fO1aCg7rNIuGCTn4tsbB"
    b"X6spb/ILc26w0yBi4sXp+EXvCPP6JJ96DFrOnx9jprBySRuwWxDc1NtY79l9QPCM9jjaQiZE1GlS8anjlfQaf3jh3JKVcwRqiGBlLIHk0IIkk9yK"
    b"STrN4qR5pIWEqcwDWKdH0jj7LJD3bNXJkVDv8T3GkUnBnB5F8DvvRZn7y95zabjceZoH08/xbIaTNIgaIedkvF3YRwRcNpOFoth5BeCUepyPQkCo"
    b"TvgoNoqUO9vztKddnOyjERva3lHxBMLcQvl8aIiJ8K7YETDRiUd/DHB4Zunifs/5E5Y/TZ5lWR9ly/go25hv8myS9lHgyAd9NqQnJ506sPVsJ3S4"
    b"Jh3HKY9eu8GxoY5VPOcmQgo38xEPPEfEg9NRfSHPHomDwKmE8Px1Q6qHLc8W5hEm8sbDlg5GwuORdtf0zTHKEWWPzOqswzjq3DhS35GN7zkrxGBZ"
    b"YYt+VzesZyhc0eRWt1N0ZnDmxpV3j44SeJzZE2cJj4EP8btJHZV/IFZxfSm74eR84TSllLMi71PxA47fpJZLV82Yp+ZRYvzkAxfHXxGaHWlXjs4C"
    b"PmIGJ5DdWGTqFBDcScxMA//U1d3Z3DDrWJrnXOIxJo29POc9HzEiaz3ntjx7BgxtsZYMkw9ZTByyE4ZDp/lMZD39k0UINZ0cZ/MSiaux3w4jFeF8"
    b"6h2x4/A7aZ/Mf94v8z8Wc2Y9eZWYN9mSqEIJ74BaYtbUFi+dv3UsG44huiW4w8+KU04heEoWthVu7Q2CvXHjeA4vNJRRcG3lbNrvMPLxIaFrxj9m"
    b"hUnDR1yyfBKLS6/+P5kTYqPfS4QiRLImIk+UgEvB40X3JNQ418Tn/TmMMydOnbVxhtUEvqnu8shQMaTWTmxLi7cp2248H2o4WnJOzcB5bUBivFhG"
    b"AzFwHOaHFR/z8DdHlOjrNifn8I+daU9+mUlmpC/pMN90zzsCn79d5odcjvVFbsInyhBzWMExH9QR08WasmfR8Sr5WPxAg88vHyC34khQKeA9mG3e"
    b"peOcKEaOx2BF2DzVMOTyEE8F54SIjPFPcCN4fsFrZ452qnuFOI/BlziGNI8RJq9oczZwLeUS8A2UAKJUWouyFAaBSrKh0M+rp5+Hfm6l6KMnx7kU"
    b"EtlyX6Fz402sQ9LAccOOPSr0hwbDAQSQKmS37OldwO94hLNuWJBQcNSb6G+G7grW9UY3nt8P8s54Pu09cK3ol5aMPmrCkJmvamVbhhz5oOidBMR3"
    b"9fTGIU6zrF1NnHG/O2G+EXTfTl7OEz924en7/LCesjcN6skc9wLuHi6vCfszODlz8MIfoQ78OYIxaRzyxFV+Om78qOPmHJW9cDD46TQ4fESoM4eY"
    b"jOeAmdy4mgE6CixG+GiOfeYqIAoGUukB0wcLBUw8oUM7MlDlPoBFLD6Gc1Tlr2Va+G82W80dppf3hhHv5VYcjxJcAHJiPaIn/yzzZ7uWdTrRbz/Z"
    b"bv+WewocGT0Myqv8A6WuH6EImNztcxPGC9EpPyw67iwjNrg9UY9h+oJb63Hi6VM7mPOLmMcoPyc+njwHBbbFbzwuOWvVdpkP5kvG+dJ/dbGJexrQ"
    b"sOzhM8lXLxmtLmT4bR9wlA8yeN8tCWKc+yLDb2re9z4LTjuibNiEABb/ANavLICuFGXH9WRs8kwiwbOzQcDfso+befkBTFSuBhPmGM8iJzvQ5VWY"
    b"1d90ZYs7yGjbqtYdPeZtzV5r/nT/m/VLvEbirj4H4aYqALGETh+Cng0I+EgiWekAOXsdQIgH3YstyvkiQG70DQgaOrcIEl3WkSBEIlNcaIAbctf0"
    b"8SKBcBj9E9ZIotdpdrcCgpocPyZPsseoN89T4T5Quo3zhgHXjQmuVng5XU1hWT2Z3u59Pd/bCtBZ7qO3bkj2s4cD0WYwSU1A9/uhjjScreh/cM/V"
    b"CO3roOgrThk0d+aZ4/5QzHG+kr1xXQaJba43n7P1puklPcDaVqVZRq4keMMMOHMGlONY9xvHch4ytc4T3/hnx9jtLbjecM7UedXrlRsAkjXmmTJ+"
    b"47KF/GqQsz6SJoyBt8ef7Ln453v6DBtwzuT82GereQBw1TuFwnWa0g2N/6nZN+6sU6Ab9PUSeRJ6gNDZQrv0udwCuRHYrndwrvM+jJAj3yNEhOzV"
    b"k/fgD45ieO/5IBz6kzt/89Uef5Cuw6bOcnq4JxeJ/oGGAn4Rp6E/RE9Elj+d48U/DLSEYL2uhDcl7jxLuxxOUGTXtl++OBVBWAY9HxUT4SJgAHRa"
    b"n3SLsu997685buSeUxNv79aP+l6hjfNpEadKlnvNhHUbXgmXFRo6Z2FiQU/zr4QxvX274hr+EYZXxZHXC312Sbs3hCKcbt7/b6L4CD4xvR7AXJpj"
    b"+4dYXgFFJx/3wCFO8JvxL0nWwSq8CSxmCrGwkLcLbEEOnIjYyQdDDN+QqRjY7rLvJQ+ZEbpzNwQ4z2P65arZFxWfNVOta6FODkaa5WSP7niV57tX"
    b"Nv7dGRPOPEcf88V7Ry+56sEiTU9M+RgMtWOkJNR8ckXh6TWIcd66B/EZ+dmKMPamDb6adYM3BcaBM9eik5dLfGH4MbMzdpKm7HTnoHbYlV/jdtvM"
    b"D2ycHngDB0WTkcZuTeCvk3QFcubY43f4xBFwvUDk1Bmz4++nl7xExpqy9CbgWYYtd2rYPuMGkW2I/Cs/Oc6eESOZtY1k7MnianOzuv6ED2DhOtrx"
    b"vofjbUOe7ufWg74lLSmzgmxVsB5AumlWPN81pN3FnMBqvdftno892HfnnDT1qXxuf9KDH5Os5C1IYbQaJxgxK8x1TwXHUFaVrS67K+mOyVmVZN0e"
    b"6l1kvp6FZ+CFh/DTSJFVSQ8BsY1BQ2n7e+/5aus4uofWThJyrW6fvGnJx1ECqjCU1SfHtXImUVDupAXGP1Pb0RG5bMW9s+qQVQ7g2J92xibu3pc+"
    b"exWnja+GYExCHwC0oazVUOzkBT5/cXrOPpzIxZ4qUkQt2TAALD0wleUl8eLNcKexWCDbJGDuiESwzsIXFoFagjbmiUpD2OsBDeQojpWiEpQCHgA9"
    b"KMtzEgvwD7twSeYtYRc7imKnrSdOAi2s94yXK82Ros7dLeIIzxAPdbRQzSvP3n6hrjP3x/rz+m2tpxuX57TwESay3WEdSSDlZ+7PREgkFRApnTIH"
    b"5VSvMUDF6ZUMPuTmlOoGidG/EHfi/W9vePdhqYjTHAbuyZse5srAY/yOM7va/799+MvCPj5p8GpyresULB33OVb7zkzIKQC/oEMNrg1p/i3nqt0h"
    b"SUc00XG5BP4ggJNInKyffINUfOv1BefoxLmtyp8cUXnnR8JnLnd/9wHbGsh4f/IaQPiiwpcE4/FAo9WPuZxhWdMWxyCu+X0LoL8QQBsiyQlY//g1"
    b"c24qxDyJmv6M6NOHlX+I1N9QQN86c6oYU9LFfQ8McPjrG0+vh6aRSeeRpI5zUtTJJjWxAR0i0Fpli0qxYYQEpZODPTsR+LVT8riNQxSE327CiyVS"
    b"HmAgwDPQ2kzRyTP6FN3+CfTH9RpFGW98v730e56aPV4IwZn3HpEv1fl/2+4kinp6UMTznaJzEyRCGOkax5d0zpzncR3OJUT1gY/zbIx1dX962YDj"
    b"ZdDMPnYWfdi5mlCu3gL6ZuwEOHD6uSP/rZWf9jGexE/5Fo8TvtObqj/IopwYWfsbH2I0xySYZ8cUXJeffhB4NsklnXoWfScuIQ+tg6ekJT6C6nFU"
    b"rPv2XIEaU97j5XQe4fOjWYfdE+O8dg+6r/3KvpET9+cQoXbVCaqKTKQTV/n3v2jJhRRxNBxZH178wCSZGMufWjPoBs2kHPO7ndjvJuFrk93AHX2J"
    b"39y3HaDTdPjqqw/MkBY5nhZvTj1L79qRizQ8lCvMlZlw3DUxMTRSDEs8nPbjf2BXGw+FS44JsWyIT4QidOLK/9wujhi8O/YWiMDjG9Ki7MM+L39d"
    b"w1ycOB0T4/KN93gLvoSCoV84Boy+8RaXzUgBf7weh3lxefwmZKb9OUjw7Tftea8f93aPD/+4zsQx+AYMbK076pqqDR3ixTXQRNgX6cznRLDbIThe"
    b"LWJygGtA9IiS4rC8JHoosAx5KgiqbAZZnHf7cfGfAhh1vMvTknIsL8epE1QhEJzQWGVPL+tQ/6+7kMxz+86TI5EQHmb532kKdMxzaRG5ZMvXV/og"
    b"s9JIFr36kHX7SZik7GUSmSQb96hjvy+5+OKOeP9+GDTjAq9ZJUdLi4iY1xKAjtfRnPnEnX0/KnfEylAaxsXky3ei4k8yWxe/0jeOq9RBAIr2YpC1"
    b"eAEXVt7WeZxYNc6f1w2BhOJjiZHPtrunwtsJ+g3nCcjx2ZH2O610yCvjwNj11kZlZw+ZvIRTkrD5AkodFc70YO5Iv9CFuSF95quK7946P59dqRMi"
    b"9duHN41Awpxe2/AtZp/nXl5XWNCRDuFGtCfX0Gdi/jU8R+OcFqfv9yn9V5c4dL6L4jhr5vQ7fpoQRdfMyrMzY6OIm//QZ69j+BDnYnKCdibwvcU8"
    b"c8dAT8Ah8Xv9jZcnOJc15unt6A16z007TuAwjPfyo/ipC+V7DY5XOhGkYIr1B8P0JCwLD28BzGVdv4wkWbfs8vkea+y0T2waeMIylpvCsjEu6XZ9"
    b"3N+ydY52+sZfKLz28dsPCTZOCbw3y8NeZcvI8Rwm9m51+RxIMLee3wV8QhbOU7d24NRzS9azb0sS7LDDP3vTbXKet/C0cwRSg/Y8rsk1LD4f/PKc"
    b"u+M83b3C6U6UnAXfFcBz0jlDchXO4vL14A9leQInYaDzd+fQpwcXki82Zr2Jh1Zj61AL+trQ+fYvBEMT7lthEp5u/MwCd3W3WKDOt1++fDERy/ge"
    b"smHR7tJVyJkEkbSo/NTls29xto6eHxfmJX/nuIaMu+rJ5QQ+x018nJVXbrDjnn2Uy5MXjzduofV8RgOcr+Uv2elzFM+g+0YQXk9CNOdCJDT+OJcj"
    b"4MKf5PfSJODic+fByfq5lsQSUQGfmTsXmrEWmrFW76RfF3LjjoNYHtKPn450TtZEeJ+7r/xH9r+795WjxmcpMOadoE1xvp81so7t8m8inzihjO+i"
    b"+A6tj/CAsjbgX7Qy8I++GaNPtOn67Xvzw93vyYGM2/fU+wAZGz/i8yLEort9j86LvA/sZuoc2k0MY3kdjW6328iWjSy0cZShKCoKPb//+B04kvrH"
    b"70jXAUW6fa+E10uUJqW9D6Ast/RiB92je08Z+D80GAeQzXt7gYzFiwAxZW8vnCFRq9SyhW8vsG3iKkbWsFX+8Tv0NfWA0yq+vWAiNH8RkG4vqkw8"
    b"QgfoZCSWAqTGAvgvMOjgP4aP8IFkhK8wcVTMQNUAH+E2fCQxCcNfF1Hfrml4g3qeQZtkgGbDLIwVYAPkn1kiwoRj5g/z1SzMRBJhgAP+jQWgAuo5"
    b"OoY/BHEeBI5BEHuwx3Dw//cmOGjsZAQNCMOHwSqdsBFOhRlFuAiHPvIEf2LoXYQN4x8YA5F4gIkkw5EEPPJh9HoD1VT0EDALrTq4RZg0D+O+wqTj"
    b"MB5kEkbjhfHQ8AJXhFph3JLFP+Jh3EEcJpyEqUPn6OUGVVNxvTApDZh1KjHAfELFzQOkrwNCErmgPCDuAO3MRUDck3+12wsAAWPRF4P4DP5rKIzB"
    b"8OgPDZOiZ1SYBojR4/lu0fFqcXKmXweoMQIpjwFlCKCnr+nkmfd0PMKTKnFnDQvwaiwQBypNRpgZIAoIXUSLjW4FIUtHHvjz0yAM+gp6qjQDXNPh"
    b"Z0DM8B/5+3yf5uck3tApuwFsh7kwF8D/hbkqkBa/4SKMSAWA8GImBeM/ExrWWYQ5UYSaY4QKI2yHfmGC5FsVr60/rHwswoAASIbhT4VOwCOQNTzj"
    b"MoDqUKU5+BWLsCqiSfgjYPxieJAMgZUJUCoAHfe8oNArs8vzcC6mr9OSh+wTkZiTFkDawDQYDAhouAAH7PQCYvDXN17lC5Bp1oLPwtA5//ryI5P2"
    b"TL/oHuIATAQJ1ACaCHURsCQpomxLCeEX2g6RO+Mi9wQm6U5cYLHMY00Ux5Ac37AvCAEUynhtshwSfcBDgDkG/amApmCg78QLSERne14jdKAeZkIj"
    b"7jnyzyugonTl18BlAThEZwn8B+kXvgpCCwTGJAlrBXAHEhWgiDiQLH47Y4Eu6Eny/NjE8XttPizCiWANTFaAxjI8OQGto8KiwUDMJJ7CShbrWMwh"
    b"FOi7xCYRYQWoQArD8FTgnb/DzOAFABX1VWEFlC8QdcLbwCF9xk/isKKBxIZm3O9N5cNPQOan3C15AHrgokAaITEBdgE3AZOhinmOncRn4XiAnbzA"
    b"39JiO3+d25IBk0LOdwRmv7HQXmEwWGfMYCzSHhaHJRHX2RwWtzgs7pofg8gGFo9ORLgqsizQHUYFEDUrUPgUUvqbSHJFmTjlAgRfHBbK+Jf5Gv03"
    b"icRngKgwkAs8rmiyGHZ7qwXuhwq726ORJmECnEME8hHWVKgRojIjPEyEmJF+hqNpXLo7if/OndhLEiXGLrJ8wbKWlI1tWaNU8PdQJqDLT9CApJxk"
    b"dL/HiwhOnWlk44xMVZaGe1xaE2aobSDwHTlKaDUeghGIiuEF2kO0iq3DnH4W+0enua+I7wM4rIXCbbfvR4KqoxprXQ5MNHl0+/6DTVdRc1LwN4wE"
    b"vWDvyerIvBTFngYB+Mu///KfvvzTl998+dsvv/7yIzz9w5cfA1//+Muvvv4CHn/79U/Qq0CthzwT1JvPVMwrPd4H8DEB89fHP/qjTva+VazX/uiP"
    b"bHgcjch9UWYb8gOapNoPhfq93eJ0LBRWfW9PkORmB4z9EjBDfry3amKnwpysfT+Uc+lu33/5d19++fWPv/4JTPU3X/7xy6++/MP7gKEYCM2nrwL/"
    b"7e8DX/76yy+//BZ+/fIURVDj678ALP749U8CUOtX8APQCS9/aS2xoC8Xy/Xy9j1xBc1i8+QaWSAzdHNCAZ71xp7FcbXJzH2wZV4o9CqN2fcNeQey"
    b"fEAPZZGRXsV+ANvvQ2NOlsG6UcuzCP8GY+sXX/8MsP3nxwVwF7+CEOIo+GGEONKyhp9ngmLjBt0RYzGmQwaAM26WkvKPzpfmV7QC5DqX14Ay3Qwb"
    b"KrwyCBGkOeG/vGIU1kM/DtHhn8n7j1HXu2PzCkLf+4+1HqLrcOvuvth4aFl1owhycxbu+VmHQQDYCf3xy78FMgcSBd7/zZf/fELUgDz6o0dsrdFX"
    b"XdH9X+aiooL3H//7L/7Kb2z3DwcY9rU27wNA/LDeaOPCSxn/F0Dy669/jrjw658FENsdYQW2ckzQJEVX5wQ+8tw2XSUsbUjR7XvLf3JdsWEKWDdV"
    b"v7LQZkeuhf4IsuI3COQvf4/A/vrnAfjpkbRf/9Jv3QlGMfBzE24Xep3c/qbJ1+StZ+a2l/d7T93q6bW543l//TOPbvn6Z68hAMH+wuwd9OV8dBAa"
    b"uaLqyNI6uTbTfm2eLfRQnost3vtzkuO0IwEWF7TMAviB929v34dpRwfQBa7mHu5vnChBmgTrkV8Aqv4BdJKzNbQXFypmlo/oycaZ6SZ5CrEw9Rbi"
    b"2yu8heT6itNSfNTRW4zvB0Bq2IbFDaKBg5ffGRr8mdhKZrEjbqsuLhCBQdv3HomnIXsEEP9fkRZFBGQvuzE5GcLZT8D6iPh7bOKcsQxwJfTBc6ua"
    b"E/E2abntDfPCwvcfA9HAq71iF+cjyK1fgs3w62OPP3kW9hfS3zAVR11ktSAj5d86hn7zmPZdQG8Y01H3y199+Q22lP4ULCNg858wtIlj6zSuAxaT"
    b"7v6ISL9XwXFV97LWb4CR/gSE7S+w6DXl0W+//Cbw5e8wl/8YwJLpt1//FIkmhMC/c8/oyz96+BGmjMWDp+FPn7l1z4Zj5oS1yBxMXCO3BG2gvAER"
    b"JmPiWf8x0uFf/5KY9G7Y4C8NP+E9Bjeg+NYsJM7QPXeIxw2yBeGoE8UizFXkNJLQQQAiEc1HYnj6axK7WhGZn0fFspg6dArxY+yq6KAEdgKIR+JR"
    b"gObdcwQClMNfVXQdoc+DNhOqL/8a1vA/AXXYlIFN/K9/+t9/8R+PWHMPYXWB0SQbaDD/vv8aqz20DiBlzP5NQgR6QqM4FsZts5034Y4Hsx165x7/"
    b"JLaUfSLJo4bcnPHXGBBkYv8pEbZINf8WwPxjXwfnxF1xqTv8jtwdihOQsVeIbxA1320EdS3PlPlxk4qUCDtPyXyxJXtaFtE4FcTx3Llj6g/kt5+P"
    b"42uSmiaAXSDoimT7+va1iWQAx08X8v69Gz8/+hijxDrGxwqLx15sG8d1A6OXfjyoJrdOpIEPzVfW9ffHeMCLVhrWS6d+iAkEcUT8LDG3t+0aIoC/"
    b"yugdCEfK/B1Tm4rRyM4JWVrAvlnjvXfB8AJ5rLzvosiZw0/oSzbHeAu6j+a9y2tz35X+loCL17u0w7rHqfkam+bhd5sP8V18FuUoGyhaLlTFlu+C"
    b"sZgp4hGGo5izOvpocqkpLpDK8XhBWEpZgtBe2aEmC1O8GD488DsGVFxyFec2gOoxs8Bsux9zxH813Rss7/7WEq9QhJTpj77k5EU5Cc77O/RkvdEe"
    b"uRmn+/junTm976w0SUzd+PydT7TOfGOm5LiJxc7Y8timx298WQpXGc9PkHvaE04Ceu8XRXhP1MPfwWqS5f0vYHj8aKlrHHqYMM6Z2PC+Cc3fg/PO"
    b"fPxu6eyhZdGnLYVcH/5CdIBNeWjlqWHtLjg6I0fjXhU9pJaf8MG9oPNzDiIlw69tX+N4x46lbdFv1GCtfjyCiY6uuoArYPY+ahHo+IVFQhT1/pyS"
    b"9zG2zINXtrMCGP/lOVvBZht3P6b8nSmG73r+TtxhMUGUzMrNDo7oom/82nz5B2SKV8WMO1J7Hs8vxAtRZMEbw/3dYoVv4GGTHX2QdRouxtxHxO2E"
    b"JcEYzAkOJnbGkn/z9Z+bzGtGhvxiceypxjmme57uGvjpuRd5c7E2lmvDASxmzlNq8czkuyhp+JKVfDxL640vue1vl9HtUFlL94Qxv3/88h9AZv4Y"
    b"QP4XVonO4No/+QSbAqZXBDWRzQvPf4npJ4ADDujNjxFTBB2XzZW+CWP+R98Yv//qHBNfPRaJ+f07gpvjrzOhUItJ3ZCYOsIV7z/elunc+cAG3lvs"
    b"4xMB4pIg5FIdH8DIiz+4On2VET3jfvk/YTX+Hrx2HDNG9ORUgY4rgYie+878JLljCAS8qQst5fwLK2yL6QPY2nr/3VKTHR1bPimU4h1G3PX5mbyo"
    b"cYhuWO7vTYR7GObfAki/9QY0/hbg+1ev6iCXVPV065KrHib0Vynk2pWMczfLSRbk9YMZgvz/iihco6JIjS0MENdjTkey5l+gUI5FH+fMIWd8EMTM"
    b"WWkTCRBqAWn+669/8fVfIiWOpQ9U/l9N0fK38PwX8OsfvvxjAPr8kRR//UUAbXKgkC9SZP+SGAAYWBw6gDYncH/9CyKlnKiwrhACPOAl+PgdPhBh"
    b"rjHK/V28D2D/GuzPnYKutoElQ6i2MFZFrQPmuaGPgS9/8wbYv4uag7065hztQZwMB8P8O3Nj4EzHjkUnvGZftfQi9yD7Wpfvzdovq5xAdifKqkvx"
    b"2Eaq86qi9y9Q4vF+JXsBsFH349f/GZD2q69/bKLGJNAGaGBl9z4wE3aqPB+juB8dQ/270ImsS3e7Fjqx+p6cdUGrjQvRxeLurqjTrv7qy2/cXWXx"
    b"5vhP6Mia9MtC819jQXmqjlFWAfz19ySTwBahH7/876CiMfn/gxmw/AW2flCAFvEByCMUwfxlKIB/I6f3vxw5xGVzff1TYMO/OVpSX/+Vyfn/SFYY"
    b"aXnU+p9Q6Pe3XnZFMhTtWP3qbVwLQ/0VNP5LFBk+M2P0Es0Yz+yf4/EAmq//PHCXqobNMOCPALaZPoCm9ysyFzMoTQZEkP49njLGDUoz+AXIg1/h"
    b"oZCGwmDCnP7b//3l33kExV9a4cb/jFHyX+E/AoIZ5fzNl1/9t1+T/SYUyIbfv7YF0Nf/Bar8Zzwc3shDvumvwVaCYd6wyKjbv0OIRh3/HZZs/2Dv"
    b"AiIA0CMBFYoipn9mas13pso+Xuvliag4/LnfQbVK6NMjNdz3iWT4904ic6rBF2LMumyc6e2vT6nsJcVKZBy6gU4/Y64RHiTf+f0YjeLbyvAXpBUD"
    b"fUwtQAKkunnrprpH95kpwKwkkhhYzNV9YKagy3l0fF2kOBHmY1k32z0slpF3o/Wc7JCiAHNeXsxQfPsSed0FnH4WMk84mr9IdoX5A9/MS57RYRao"
    b"CaDhwtsqSNAI+X6Ts1YIBYAd71ydh4+jXt1Y3S2FsexscawTdsJyhe8HPVakPV276tqdy3MczrqFFh/pb79FY32kvv0WQ/wxYVdDZztuzbrfkyGU"
    b"+SWuFaZD9pj2GyZBCrGnS+r9PBLjr65Oi9GQUQT61dXVNQUjarKx1uYBdBAohF6G0OAIh7C+1xYMZGh85IQKmYXPN++ej6spGIYgTh6OMXu8pCG0"
    b"yCFy4etWmR8Xbb5YLG8vr24/PkE3AWV0+Q28/vz5G9QI/kHN4B/cEP6Fd5EGOSOdRUekzaJ7fG9ifajL2kbWPn9G3LEYYcKKANOYLe6EJcxQ/ub2"
    b"9sKC9uLKnDUCw8Y62qe/RQBEyL3JWVWeofOteBOAvFitZW3fsq7pvsBvLq4wkd7iH7CW6J8I9hrMmaF+AWJUyX9cdHPW7eUmBEuJ6BWwYi8xKrKX"
    b"GS3R5gpRkyobgfGti4OoEP7vKoTu0b2dr1XAOzjFsnFLhRCv3wLloA/P1/GRVPgF3dirp+/n4iVanQCGeBwx1/jzZ4xMIiZM4G9QLRNykhB5S+7+"
    b"whiyOR2AGaMpXIXIIdhbByma7X4+jhA6i+KaP6cp6ioKf4WIUXfa4OrGhJB0CUt6nNHVE6aWCD7gFLHvqri9wI/oYoP+5UWQNAxeLHdXFzcOdJDy"
    b"Z7N7PD70jvB29WTRU8owNAWkq3x54dpOugi14MV8TJrB+rzYAF2lcRE6nZsDB8GLwM8urm7wquE2ANezc7WMxfJSPi4XWvHPny+B+OSIeZVAUfoG"
    b"04Cn6BZVjSjS1elagmowX97YFERmglI3NrJjMq7rmi/sRSGkIuhuvvv2W//ySwwF6R/vrp++vnFPewa10BsycQL1hFCJKCvqJWKwyFg20gitANmd"
    b"irYL74FXL68iE1NqA+puJ8FYSFssZoSnRVzNFNvwOkwzeEZkFQk1QSP4g8jmAr/z8N5JPyEHL1iKDA9pI+vIY2Q6AbKqJvGYehmpZVIAUqWI91mB"
    b"b91cbPL2DenkRdID+roIXVAXr1AoJunXqxFCvqAwrTrI6dlGnjkLvIXomQZ14+RWM/F8HEHynGD59YmYTOfgJCJvrq5snBCx5iEjHXxQaa0iOkLr"
    b"QITklSkrkVrRZBDzupGyLrvKobvFL7GysiTqjU2Lz1euvpHWITfFXM4BP3gIx0q7RaQpN1FFW1qaMD87e0Ws9rC4JATWJ2ATnv/GkqAWPxOu2N+a"
    b"dcMYjed4Agjuxgnx5T5MluDnWBKMNHKQ9OrnGLSoPdazpbkWQ/0WPO/AqTK+tLCMbR9QgJ61PL3fH0gJixKMIkGSsKKvgO0pz6G7C6sSQk/oaQlW"
    b"Mhig14hBnq9uAI7IgoyMedFdgjWyuwjr4hsE9ulI5DZmGMmcwclo7wh1n7Y0BS3aF70IyUAuJq/L5iXfIH+pz5/liKI3iH1/e0uY4/NnhHBrDW3a"
    b"unHLiRORvb+VI29daEsLv6iqPQrZMZRFC7f7j6au/Pbb/XfmY5BQzfekb6AiUnwVJeXQPX11HeFxd6CONHzNTYZcLWVJPHwE4fLJfElMyCPCA2Dl"
    b"75/8DbtLh4a7ehZRrPvyj0BrY2xhYYT12ZMiXTtqhqwZPfuJGreGw5RpMqGNcSxWXicGpDoJMcBioj5cGvn2qJFP+n9D5+slkCksronDs/VEtJmk"
    b"vlJXXeiGXR9j1mrgzyfogr6LEBKLRHO9AO5U3p8whdPIhEkbmlqW9+hRUA3zCZSrAI9u2SYYtx7qhVGWtxzloFYkUW+fUmgXs728FowwqhLCvzMA"
    b"B5QEcUkD/B1SYRzBvg8qsGqYRQXQ8eD0ZOfSNWaK0EXgAr2GldInygjB+n2YvqYR86AGzz/IEZjvJ0vRm04JBglcEBJzuLh68mGEE+3x/DKJbScy"
    b"WlWTuM4g9Bs5IsmqIfTdaMRIM1+hWCnARn9Px67dRcz3ZFLXtBe7fnIkaA31c4xdW6UBcKgNiD93/bcj4SiDsbzESDmKSdOpMguQW/ruAm1E6sDP"
    b"ogEW2zsCeDX7kLp9Mg8QXUsgcZB/F7EeTH8Pfb0FzFEDfeW5Q+qCj0p6eCg+VLK3F2891HRhtSPnjm7fMmQKn1WyGraK+dotHhWcgv/+i78KXATR"
    b"LKzPHNuFZACrVblYy9w+kWMD1z/4ggtCjby/CFGfQuQkNKr6r3G+3r/EO5h/AZXIm4sQ/SlkJgKjWo6oumPWUN2scxFiPoWs76JC/f8NxSG//ilK"
    b"K/r65wgUqLqYXoTYTyF81pj0SXKLzTAeioVCLfz6IsR9CuH7cGSz6o/eJFqoit5fhPhP9mrd1Sv1+9bt01xeoFb/Bwz/tzik+HcW+NDqQyIep5Lx"
    b"i0+hMbpsH1X8NygUicK7VhVeSIhxBqosNBTPwig1t9P/C9S1uxLjCY6TLxCsa1zrbwAxCN34bZxKoLkc4cP5cZqsYRuqODfUyB0whoBDC9r6IvRk"
    b"f9YT9GBIl/HXiTfoMqyLIZDLBWIDM66ki7eb24+WH3qLvbfvLy6uN1dgzuJ7Ey+jP3z73cf3F5+i45B4+/Hy6eLbi+uLb4GLbwC479CzaqDHj+hx"
    b"jB/fo8fVeoF+vL94Dz8+sMmbi+cfxE9X9tiKuLi9nIdEVb+9UMQL0AcXzkyBiyC8CV743hzy2rnDiyBQuJ0/YHMTIM3Q0Xxhonimnz+jJzB8ZHS/"
    b"u/Q9Kru2kOHAwD/7YfPlbz9FFaTQI/pSVYzLiwg8zoTlJQmxwqxss9vksTuQc0JoiD6NjAbf3eLhL4Wr0N58HBJLbQfC1lJWgd339DVWDBT6Bu8l"
    b"Ctgo4Dco39mhnV2E7IOE9uYD9BIMWsNIt5e7H5RPnz9TV+HLvfmEhrFjSLgjtIMJRc9mGfVsomiqzKVb7fajFkFPFuLA5cBli6WsYdfGegEECGSI"
    b"3+HdO/3bb7/5RovYqf/kp52V/+23Dtw4ykOOJlcfKat3fCAE9f6N1f33mId99zovrh2dfP588eVfoV13V4a8TQh466iOJwUWiHaFFKwlgWCI/+Dq"
    b"HYfHgaAd0pAUOZdcUBUJfcAYyObpnUN9b1D4UMcUdQHLHP1n/5P0xD2H4W/G/Pt/iEYM8BqhobVAFxd2iG9/G9xEdFUBIqRC3FVodvzNh+JXIen4"
    b"O3EVUmVheXu5/xkH86HAzv4ZTVHId7j6/BkKKQoVHyO3YJHT3347I39/d0sz334r4R/Sd7c/sDTu7Xsmec0kQvCLpRx/u35++mEWpj99v7lGcDsi"
    b"u0hJoOyDS0VfWNS5uT1iChVbKnjz/XEaQWAt1yxdBQgN1xegvC48Q93Jqvq2oS6+M5SZjBuhByRqNkjQWCc8/U9RvH784iJoT3kDQH8XRb0jqehK"
    b"JiCfVH59tH/CdG6dVkObip5U75/Q0HFSzYk2ZQ6CzPJ4Ak9ob/r6B9C/5Bs09TIxmkLiZAE65Bopm5YMDULmPYwXWGGjAx7XF/iAx0VIUrRrOoTF"
    b"M5BDiKT5XF+AIr3AQeRrJGGfHSCYVyJe6tayCZp2q6MPI+vml8YvgUmtZ8SnaNDPny22td7YywvtIwikSyx7wcJFElQCute3CvLwdPwWRgNFGDDB"
    b"vpZukeXzAxJ5IJ8//cB8Ch8LhrjgBqcu35BmtpxBTZ3i/iiBQkOHSPv8mWgJqEDk2FXYLBhaBa7+bcF40v9RZA6Pz1ZjFDFBzZ3Hji6ukYr5Rog4"
    b"C0EofPPN0FVkCR93Reyh3Ei37tKP7qagsdzvvxuedELZIJpXQ8PELDMmYj5cCj+Q1QE7yHqyNZT0cz0C1PX5M+A4DLhF8TObivDJTP1SD+mTxfb2"
    b"SFMWUaGtSD+qIpSNYsygjcCX/vZbTFdXN5YIsWge9Yu1PVZ1KAJt0dvT/Br1bunk9ZL8PI5iKxjTbL6yqoJfdraupYzsysT+8db/ZnOE/divqoJv"
    b"ejLb83CoagpAOd/AC8yzF/MVMJ4uRVuQnGjKa3A0xMh6CV4HuqzAR72SGoCR4KVohn+/J5X/xsr9+vIbUsnEBFhiDjDAxAUPLodjQXoIL7eTChAL"
    b"YNTp4JRba0ikB2pydWU+3KJKP1CfvofXYEJcWIuMih2jgceVI2jSQ6OrJ1s6OcTU6HssqK5HNy7QwE2NIDmIrU93jy0ktPTQFPUHhH5LGAC6mn4f"
    b"xiXXl1O0Gi7mJhGEG7Pu1DOYYwBjMR4jZIQUKfT/tPZsu3Ec2b3vVwwZgzUNNpui5Bj2DJuELMuwk5VkSFqvgwERzLBH4qzmQvSMxBAkgRgbJAE2"
    b"gRM/5SX35wDcZLXrNbz6BumPcq5Vp7p7hpTWgGVOd9e9Tp37OXXSny4AoOROTDYkiEm8Xz4dmpMC2C8sFhtWSPVNxYCdARDh3553YZ291/NOc+xM"
    b"xIq16MBBcx38CIW3t1u3MW6Db0Abo668YI+vweyvWoSj09Z0BsQBFgowBTwD7RK8CMJA2Rr2D49aMOhMeyZf1TyMzwD+xoaZuw4FjZrAbnPlsgWc"
    b"Gy8CGVnQRgVrsIZrABxtmxoXXLGyYT6YCVr4R9PnuC5khJwmfiUA5LlUdzhGzYO+L2CXgXHhT2SHMIATeDgy9Fimix1RYFyC+Z7lRMMCfYyZEY0E"
    b"Ir0l8f7ADD0DZgiYGZDP2kwFD3o7B8kmyIr++cYBMTg1jgKvscUT6Pvny7/y+LylvGBFTuIDDs7z+7lh4vexRysZ1DipxQv0sHSbbSMfNLD9zC+a"
    b"EYfFWJQ89xHNXDosoCg8tXnwgIjUD5MVExoGJ0ZskUlDROMNFH/jCEfsfG93UfiWELhxsSqepvQeL+dYj50W9TDELCAPuE1wuC8yDfzsOHYkRMcs"
    b"YgcjzhVFJRgNItMyQ89HmWydGuLE2e3SIbrdlI4czk4DrHhidgo4SoEeR9XNwoeAc4zCL+KKcNzYxVY4Y90OHeNe5UVjOMcISFRTI/ghakReNDUy"
    b"mQ3g45b6dLlNf6jMRHgGJtUQ7WbcLcmvyE9wx/BIUkFjTdgBORWw7BU+34odl6rmumQnP4HyN9/ghvLUAl+4SZoY2qOmj9Wx6EXUKsqQSFXGbGK9"
    b"lg8Wr64UFsOA7khSY1e6dpniPUGAAohgMIUuvQAcXJ8H4/702RbXQgfZ1pt/JC3pDzYomHwuMfahqkol/z3XraJC1WTjWB+Tyl9Unq6aNKAhOQpq"
    b"F0Xt6V7/F7lC/hqKv5S4DVWDinyo59B5LWjcBzTZQt/OWKHxPXaiatCqPoLHcckrcRnBgBOt6LIqOBZ6eLkMipxXlzZrSy8A+yt33B/nCuHAU5TT"
    b"nGClP59NkXdKECuj858QSgDr1/8EraC/5u/ZhbZFAmoIL/taHWzR9fYlf1Xuj5xGMXkLzCMjoA5I3LpaEqRwZozm2MZqhHQl7HRWTvqLGE1Yjd8x"
    b"Wqyyxexnx8doSJwP24nFChIdWUdV5M/vXxdDdpVEIzl+bXIaFfZmHs/jxZSd6SmDtM2rwS92B0QMAwklZB0ySxXrBhnABlLvA+ldkDYF8RHSrvYr"
    b"/GHo/ttq2O/LMJAlGGdgHEzjCY+mT2YEfJWYpLdkUcKxpv54Ym2Ez32DV6aUVIaHiN+yRTmayF4e7wnSrDqVI7TjniGyZvQFQI0/FMl6f3NZSg4K"
    b"w0+v/wOdwsWV+RVp/8X68zeclAVPo9Rik6fTWHahn+qbXowtscNVwfVaVLgg6I4Qz9+xh7h0glrMf6cQs3+oo5zvuCNoarcoMLFOMfR7KFw0fqf3"
    b"UKygXl//i7jHU4TI6++X1OfUYNX628W4FpNkiQUH1d7rl8+eH5PoMvcyJvwmeRz4tr2l4kqi0uzHsxmQsGmiIrzbHY9qZ5QBVyi3Z6ZYZrWLqzgP"
    b"bWh/+22L974K5tqYR4n70oE/jAB0FB2mw+BitnLHIFGtzuFQPyg+vw6yjNuD5nHuSYYpztuxFD1BYb4dxMF5zhrC9D00mngjJECC2B8/Pv28aL9I"
    b"0ENtsdRImVKilvy9tsNtcknaPz7GJ/gDDxLbhC/kJ5eQSFYpKE8ueESXwyflcH6E6UXyug/xe+Jjy4/Qor7A8uaRUnTAcxg7a6e+JGcg9pc95iw3"
    b"ee8gZeB7PGM3WUlTgXnumI1Jj4F3HuZuPKPIP5cOj2eHR/kNUn0+HM6h4dy5lAPzPoGTq9KcmPWO+tMpsHyc1hPY8XI2GWYnwwF5RB/PQPprH06K"
    b"dDIrh/nZRZLvSY0Mv90bzuf9p8P2nz16cD9ji8PoyWn7DGtkWYaVLrwPMCYZhAIc+YpjYkx1Fz3w8RHDYnHOIs6DgP7oqF+CVD5gIf0JnGcQkp/Q"
    b"bQY/Hw5wvW62YAWfz7PWo/4LqNtCd7gR7BFI7STTgwg/BKJG9RGuRv0xlAERqTTO/eGuoAdEHtvEUKctMsSlrXn/xTBpeQAtAtAdwvlZDAXkAIdS"
    b"9ALBS4H4wPmbDly3aPIPDAGCgHqh8BFHb6IDT1NxpuCDUB4JigFPXJjccZSTP/J8+4MX7VDmhHd49/t6Tc7TgDdrEpU7syp5enc+hP+a4zIkA+/6"
    b"PUzc/9H4VraDFwdgLuDsViU1nmT5wEgTJguimQu7S4brX1M8kMZ2ImF5hby3SfXBWIqDkMQo8Yq4ZAkf9628+VXMiV163kG5KY7wcryHGE352eN7"
    b"P80jvoSv/ljXSaxKFyLLLVGmSxJ6IouM+oOm0Pf1lfH+K+rxJq7K07x+74PWB2NMiX8TftGOtj5YlgvAbf6kVV0EyU8jsaYBfoHh/WcY4decqxJF"
    b"EqQTYi1qiuX3cckC0+smFO5VBTQwzwtyLkD8v3/zyzSASohn93IRhpJhcNcPb75BAhWisCQE7VIjtLKW1V6A+CVRblCG4touYxmCQvCQCf1rjqT/"
    b"Aw3pksKbvmt9eSttfXH78eO7D+//5Z2fPfzyLgaVffLVpywYwjrigdx0Ycp0NZhGdcmDzdURr7pcmLK+GuI4J42mzPkNsYC/XRp19UIAvhIyYu97"
    b"BeqNTtR3OHAoJ0DGOooLERjQJQiQa7sIOImwTl5rmV4DDZw9q3/z1wUhjeSD01xIPkKxYVkuaQdX0ykFIq0Bxpb0589UDQBS5GjhyQ4ac8rF4XPW"
    b"eaZ8Y5QGqEyAbN0IcU+n00OOCqLJZII8c+oELeDoAMENJPwnLoJObN0LG9iCXH0buBGguaKhYN1tgT4QNqJFXMVh1pHz/exZtEXU0r5rAgHmySt5"
    b"VihaoLaKRzcrO6/NvsURdyTYV3NI68mVftHcdW9WAJubdHlFV7vZWqfzEigwmTY5qkXWTXbWLJzuNayUKhNzgaLwgjv3j6zupgbj3ayVYAgBwv0Y"
    b"fsyeL8gNvyQWrI0glKS3bty4QS7CyFPIYGtTofLRRNbqMzkE2aLUfqjjpPsus1PbyYrp2SIc7ESu4fpzJzljeKYXGsYQwLbIKMkMvEP/ZrQ4kFdt"
    b"KLcmBQn82YEaIdvCnHrgIM4m5P81CpOW7NnMT4jFMQtByBZGOTBecgAw+dW18BkJCAY3A0mRKGh0+PudZpIgx7pvWj8nznieOXve/JpUop1Yp9c+"
    b"PJqNgHUUjpMAxO9lD/DPjXTnALiLw/Fz4OmkdHJ+Xt9mXlkuECJEeLOo7Y0N/ggbsbWzsbFGmC05YwTHWAGXlUbQvaiBGrpWnDXtlcGQWE3BaDYl"
    b"tlrwnoFMXxMxGgCgLehPZ4QomU2uOwqr/7d4CmsHde/bi9iAhiI12tB6wYPbcUgvuXoivUnxE/qhO5A650MpZPzTXTEY07jdQdIwNuwCxzXM0Iv8"
    b"i3J23H9Kyhl2KC+uEWbxFlV5ICsqweqQiILmwD+xAiuCmhApTva3QmR54dCNmUqpzMIIgNCy/+I5YcIN6qToRJRgcQQ26AlJ+8eUY2EZp/VvxF5d"
    b"Sr6hiChcXpPjWs1iET3RCVeZgiVXUwKRE+ZFpsznjOm/rkIzE9MVhAkgT+CWI+Q2bFnXnAPLDsC5NMFfiiDFlAltgnS8ZDa0CUxPlG1ZttHM8uFe"
    b"S8mM2EZ9H14LDMg1tM42nrH0spqW+8LL5F2Xxu0lK6voRRF4NoN4HYZkRbSrBZ73Wx8cvT95v3Xj6EO+zegjeriFDx8e3aKHj9ajS1Yw8QfesbL+"
    b"AXDo+frN6tc/5a87Nxs/fyRfPwxf1T3YTGI2NWgibz7wlQqMXZdBmpBSxMUCQhnfEN7WJoTtUIcirCAW8pQ5kJSog98rCqBX1vfkRV7TmbiaoaUW"
    b"Y8De/6i3awhbSCMUpnH7+R6qmRDPuPRMY/kTo/IguxFRGdKDrZGzSr84defnok+yQgoDMMYp2LfRobo9Hrddz9zEcgCoAZbubv/wqA0y+N5wHLEm"
    b"HMyQXKc9sa5c0aANmbhWs+hWfUWbOOPEihrl7OTuGH1QVLd9uyz7p9mTcjZpk+qUHVFYvy0N6p6ppjuOJcVhDYuHs5Pg3NmsI1f/J1sd05S01X3j"
    b"MFfXuqTLmlgUBQM/ynveBn5p7TCbYhGxU1QElfaZ6EQ77jqZY11KPXH5/67YKS4pMUyDXZYqDlGF2dTLH1RJzlzo37MK3aWi3u3UDw3yopoF53tr"
    b"q3zpLpIewfgBOpp/a1KcipMaLYVPdltZDNYS+9Ox34by+9aRrhP0xefn9kPS8XVl2OiuLoqokKGHNf+vPAH3I0cFSY2akzW1Nl46ncEXz/rhtSh5"
    b"lFyAgrb4imNeFIJMxh0PTyiSGegUS/JsXKCePyRfhgFU1R9qe3Na6aQ/J807VN4njvn8nFnkakuBLAXnA6lMQG2yTVc2qoR518zFZA1iq1Gn/tmZ"
    b"Fn12bXti1kosMTKfSJ2ErGYmTnpOs2g7a2KgUIpkSfMN1Do0IgEttbbw2G9vtz5TpzVU2gNZnw5FUa9JeEjhPxpjOh7ZPPK5EyMz7Yr3u0Oan9es"
    b"L5zUpjkVypFXCQmD5Zx1TsyD23lIUPIEI+vzG/TmqRGLPdgd94GGA4ihbx/78Nkm4R1SY+PwNztBccVgW/QlrG+MuGQ4NEWynxQUC7g4qSoQZJtB"
    b"5MMaKcb0km+m0Sn5JBqL0rSEw4vnIKKmYGxyRbT5LFAgy5mSKFLXQFL8lJDmpp6RwzqywT5QIZMygqKg1TcWRrUomyDNr4pD0RaaWZQ2YYOiABHR"
    b"cUh+IRIoen3VEpVExLEoae4CMLWVM8uu0NPjsgdJY5t3xOyiDcOpuE+ZqoIXKpXDZT4cFnAS+GxkrT8HiYsOCAX4Ue6q0WLeeoQRvsru8ZyrvqHR"
    b"qJPEjNm65nZFTxPNvRnKHuIIsD5yDikG+qW83zVo6+dYJBNRChqlrUoHOe1v/BJgzx9BbDPRk8ORaT7HEEZbdEe7IbEVv8DAtChXTDhjvdFBZd/I"
    b"0ZaGnOABEx9Y7xyL79Bfll1iGZbiA8aqlapmBbDESZtYaMydwbpllJRpwcziAEX9BBAKQ6pHDPM8dqpOA0+UEqogdSPNKlAaYrbE2SD4xAaju5xm"
    b"P4okHPam3T8TSJej2G3Cj1xkXwG90ztA/N4ievEcT3dE2qoRNftCJIRPlMDCjnnYdKw3cJtRGSRIch1YpYvDjCIRqMD94UnT19tFsVxBYNhqHmsD"
    b"Y92AjeTWME/2DLfsp+yjhggdrOp/cdSTK3Aaem9Gp+iK765suOdvx6k2fOZ9583QJRaAHf3hODQQJ/yC80ZRpbEA2qzx88YGxRPsclwoFKfSszlG"
    b"IRI9blpWmlVKFfdu7Dt/+Q8wj9iuPFDPzDvWB18JXXDvGGiHHBjpm2vXJ7lO2zVfrETOsZEcxipLPB50dQ9MWtTJwBnF0E0X6YTvXrYlSYP4PX/5"
    b"TwXGMeBBY+lguvGdhnzBYrN/dsceTxOY+q8+T2X9mk8ytcY1JS6Bg2YxNXi0sJzvsi5H/R5NRPFYeXOgecFbXgpRT5dkxSqwgPJ/lB30d0slvq5t"
    b"lpd2VaPGXwVFsAaTRHShUUikGvp1Ac1Ph8NiLs4wlUEgq2w6E5gx1zcZyDHNVGCrfhi5zS3uJDU1I7DEy6dq5xHD3KMq+84nzXedyvjpG2U46Di6"
    b"vsoTH6WISZVdN4mmDPfGeoGu8bvSDFnvgL4H+d5guZpdLRqqXVAjTORG1bVRWIMKjsdxEtknjoC1VG+NjN9tkCGUaxAhwGhIqRmXCWJj/iPYpzRB"
    b"3/47pOdjyEZ7YLkA5uiCyhBR8ln62LxTyVdGshVsN4tYKnZgK0ty8fG36ybjw96Jz6FJxr2s2WxWgQeDfWLRcUmaKs7NRyLm0kxWg9ligVwx/cmx"
    b"SXklXfPDLmXru1kbgsnXigV2QmpNWvhTaXdrJzG849HImACGrPz/FPhuWqI2DWE8fLLYpF90n/r2zfQ02Te0uOxJcNKBMw0vyhzaBrg43RN2evWs"
    b"9w3PHX4KhdvaOaCgbMUKixLTyipI4YnD5zizKWAXaodZe18QxAfm4ivyiCSFg+WnXySZ0C/h9Y1gKK8JlGziMhDISNICCsCchpG5To6GU3okQyJa"
    b"UkEA6y/o1bB4SobIheQjzvwi4pcgvdx8PxUQQCebZPv9JGUlfSXzUNgEmCIw3ybfL0PCFreyic0nWza5MKY5gpdbXM7L89hMUkmHFJrd2vkwwBr8"
    b"puLbNxOtHleEXeNRJ3yumhMS6gmUk4nBlyDXzp7CRyx2KKIuS7it4jly0S3NadYCnAEAOHr6dFi2OlRySyJtYd+97Skz6PbqtF569IHW9hyJzi51"
    b"dzg3NPy6Pcbne0CInLHUU7asJBGAbkw1KhiSzs6FFw65xvWy8PkDNxQX+BWH09ACzsuHiYhLSqTlE/dhhq2Q088AOA+qIZmczkGyHLaqKi/OEyil"
    b"HqMdEUj/Yvb88MhhZzLqCd/k4u2kpueGVFp+4hN4HuVRljXJrUb6hZy+7xtptCMOzbSlIdFZskxTo0kCESeT8ooLwgIC3hDtBXUCoBGa29jA3hu0"
    b"KLSS5RWp/jwNrGb2I0LWaVCgcOoK+HDa8Wn20hkcgtE0vLgwmqelqhif/O8KIAzZ/yJOoJnoh73Ekj5r5HwDyNFZYCq6IbOhtvgUM/QQfukP5iGF"
    b"IOMonmCye8t0oNBH3iyMyUIuSR0BcxDXRkHXWA60Ob/LYshwz8+vmONefivQMj+/VexRbe4R5Qrrw6yOUjizGdebuHfA4YqrajSlYTTVJKhgWTrG"
    b"a3QQfGDOYmxXY5eujS8BP8YbthxhndFXlkb2dppckFRTyqiHSxooiXFjUtWnrpy5uC79sURBycHVSLmmle6y3MgDTkPHwX/rIpIlouKYZsHLFD4T"
    b"RIQ660khotEsN5RY7S75F6NJZImHsfe5jULNYxOK6oEj/zQ43zrT2MFX/ur5igVEGvlsoWLqst31fmYNoM2E/Gkt16hQQfypRMlQWw8OmY/ndz/a"
    b"KWmg1xEs252/ErKp5mj6I4F2BFHGveCaR7wO9I2Wj1XzqXKWPwb/ZjPL1kEgnhxzpYhmWsR+ycNdZkNRapcUKyBBsampaT8Zg5XD42F/kcT7GXq7"
    b"CMbDJrsNWS7CObW6Lp/jljLWjkCc1Yy3o60dm7c2EhNtfto4Pe2aSU97Pb4S+HdCFPOekZC8nEN5zaO+k+RgOVOJjTUbAJkNw+9phbvEd8wIYmUW"
    b"oD6fLmYovLTPKAoZs5b1UZh0EnoQXlx4OGy2xq/WGdmwwTXz4FVtMSZH1wa+yq5dpCJ5qVvP41kub7qR075VuADtKsbDO+wRfBaCGbukAuRWgLvW"
    b"n95TIfFvVhloPcXtHx/rdR+wKKyF82ahVS1EMZUw8J6EgZog0JS08MdkVznw6rkC1rLZVxem6lIzb4zhW6b0E2/qt9P7eQ/rBJteySqpxXXpDRNd"
    b"gxMxrffGhmdSv9rtk4qIMA+/2etnJRLo8OovoNBidmxeQBnWQiTGFTxReFUfrquAtOr+FaP7w2yKrkm0U1FIjALYW2RbixKrdUMg8KNGV7I/JrsY"
    b"m3NQaRL5BVXizGUKVuNGuxMM4bXJSZWgnZCUbH5mQn00h6VHe/4Lsi6EuR88abttYJYav7BNk5Rpd4765Z1ZMWx/dBPAcHNHbJlh+fBuwGqkGM+D"
    b"sutT4u5elkk3c0zq1LHPYqwmh6dK059KXgNv+VjVq9lRvv3a1FOvsaYysbX4rR3RNl3Wev0/FGtYuW2XLGa/pavsgufem1+xH5xBt4qIwqEh3zMC"
    b"+QqH24BLEOMlhkhMRosrT13ljJnjBY8KY2Kbj7Kyo5eGfmcYC0PVMJLB8/mpzIRNtezOy1NLzyhWHb0oLioEiK2ItymVJzqURj7D9BYOO/8gH1F/"
    b"tW9lDzmrdk/LIrx1r7TJHM7Gs7rl6Bpm/2B8oSaIG+WOE3J8Q1dVud84wgUPBr9AfTyUK0dwjnnQfJDbPZCTXhxQourGeM/oFmXJWMK9r7vNUeGT"
    b"Wfv0XS9gDUzm2fCCrrfJ17e25icdfLuDb/d2R3u726MQDuwih5J4RtcgSoMGrphbjtee+FG8Tk3W5ricLWY4c0TlD06m6O8+LBen2WEfNo5XLK2s"
    b"fzCPKcxUCnRjMAMQjF8I8aIn5JauOkvmHMeMhG0itr/RAeHbd9D9juyo+NhV7x6YpPd4FoRYYXS8m6f/xJ4vNYdpxae47rcxEUYoojc++JNq3eeF"
    b"ID2f+nQjuXyE/emJR3Eqtl+jLafZaK/RKtohh9vQGz4Ee7f/YoYhTauzhC9ihv6eWr0bKFOUkAIt+uEWevbcNqj69aVrbI4OUdRQUAHERkjgRGDd"
    b"uUxbNSNvsY5GzNFMGaTxIwiSpWbsantyPIrqOmsASW2Z9YNtI7p8Dxh+voq7TcEDPqtIweRUL+quMVDLL+p2tZo1ywots0u6nif/TDNlRL0UvB+h"
    b"GN1wXisk4QKhWIOvR0FPXSMEVMmvOHbjmvlkLIS1bB0f2CpowXyzJJ53yNdaKl8owa555Cey81TMcABmUVdiLqkO5dmLLEYTVzIQ3j8pUPrGAelJ"
    b"vV6DxivnjBkJ7/qjfg0K8vNDzFBwcbHc56LtskG/WVCuGeFIOvL2M9SgMIniFPdryygYaowbNBA8QlTu6AiDbrM3StGp/4ADV/EqO4xWxajUKT5M"
    b"8WmO//AJVvLAMwk+zzRQ9WVBfyMXvPKQOcod3qcL/Cr2iV9qgWdn5gYwnq1ZiBWz41vIztDYjModYOcu8OzQ9b0htNJexzYlHM8qnE8ksi/lx89R"
    b"NzfPe87fDo5LITd+88+708Id+CgwurUbQWfanGiiR5eth7vWDzqaYzTJOGrdYLhQzEeQ6CXx+YTeElzKK8cowt/EbuQMLUIRSnotcgXNaBlM01C/"
    b"Hxmd4v6Trrz+jWJMcYojB0V7B7frXtTm8DGemUFyFsBtOEZAmzZpJnjPU9WLoielktMBND0tVtgowpIl3elVMd1LdI8UQePvojbUXDBJ9FHxSVzD"
    b"xpw3VOJwI5Chhw9lvxrrVIsIl2s2MAqCN0vNxn45EL58eoZQ02HQSY8JnjsM+gLcAoRiC+ZPDOv6BQ6PvEfAl7cXFGuv6bjqiz7h5FyW+57gLVpA"
    b"rWnFJ/4S4gmi7hkx2kabijETHCWcY0gwIOGTF5kkOJhkkrQgGHgrxdkkwpUkp8VVlZiz8hUNo2MdD7AVBDsJRYmzik0yjPXtxpnFut4/ldzOuxpc"
    b"Ql9EQUT5NBCdBV0lK1zwl5iHAk/PdN08q7yLJZeQKoIO1KGT+tJwbcSgRQvBN0Qoj6iblMVTDXe8JNU1aOBHw3pMstiP1fl1rcQIKvaD0rxeGgkg"
    b"CzNhJb8u4XJFVamms0blW+L3QzvqGhdm5nE5p90ko7/WJXMisEXzwGNKOR8bFAE6633D5QN6ZYdoU/WnFKK+ou6rikfvm1+KVzW0dv8rlG+2Ht15"
    b"+PkXjx+5riYcXOK0jzAAuEzV2WYDmOs5PzevPDydBbhcBch2Dfn4RIbKCwJAaT+wU1VI9DcAGjTHwSvdOq3tcUoYpWmoQVGbKe2ipazdiAeCiswC"
    b"TTJGkOkkYydS2PNp0cD1sN33vbblGHqjA00dxCOB/8szQvSD6fgU9pKl4QtLtxtkQ0EknkW5P1vUQUowLAEfYtSppFGZVg0j0ZqWnrRcawiNO3JX"
    b"2OL6tlxrxNUhsaAgeHeVHDfJZs9YHxqLc5SnucNMzP9Sblbj/14t+Z0PWbW9kCTN7bvO0pHy3MjCUriNDbPiAQVXVps7OOMTJmp2xtFeeuoasXbi"
    b"b7K8QuYQLImJESSJafcnu9ucZHkPfqECZ293+2gxGe/95P8BCXgu1A=="
)
_LOADER = (
    b"eNrkvXt8FNUVOD6zj2QTEmYDLAZ5rbBoEB+JkZq4oDuwCzO4wYAoURDSIlEragy7gIpA2EQZrtvSim1trX1ZtdYqbRUCvnYTyINnAK0gPkCtnWWl"
    b"BtSQoDK/c86d3SSAbb+/P77/fPP5ZGfu69zXued1z71TdssyQRQEwSb0/fMJ//1vGfz3H7mlv/By1q4LGsTgrgtm3XHnYnd1zb2313z/bveC799z"
    b"z70h9w8WumvC97jvvMftv/4G99333rbwMo8glAcE4baHs4UBf7789hS8DmGUu5+lvyDMgxZ9w+NWTYUfJ3/FdtK7RRCyzTKpp3DYQp3Y/I5FsAqV"
    b"cqpQ6nF2mL+W2ixCIQBeZLcIBRgZswhr7PAstwj6IHhWWoRyTGi3CE9nCMLWr0Vh1jnGorxL5OXvEwWf2BOvOCzCBmjaBotFqDxHuctCC5eF4Pnr"
    b"uSJvEPb9jMlwQysuq7nt+6HvC8KsVyCiGvJshOcPxDPnzHcZzyb4R8BPIVScA898y5n5YpdV84zUR+irMBieHsvZ8G5fVoUTVI1tq4b0AfC8+hz5"
    b"ahaGqhfds/BRjFhnoTkSgpZz9HfRYnxm4c9vzXzTz27f/Jl+eRbM4pfYxQ1mvvJz1bu4ZgG805zB3AkwR8LMc7Zv0b2QEecQ51JwwLPirHyThP/H"
    b"/m5SIp/5FGa/0m0RlKLDiub3lChMdkhOX4c01u9xK5H73UJ4nqLtDkZVt6LNKAhqcqESdSE2K9Ggx61qHYbLM84i1MfCE4NsikNh090BaZNjCw6v"
    b"4cqDpKKYwoIAueiI4s1tHWkRQhn6714UhJ1KZKtvXtNmnL1dY7W4tCmeKwiZq+rbpOnx5A5qXZA96VkF6WX1h0KXB9ksT3XklBgeJ0sbY9FqsS7W"
    b"gARMCjTLmrVMu85Zpt2Qr7LJBQo0ZyAHX78vfExusWJ/k58oLORZVsbmFAa1uZ5CRQt5oEezPG7D1dEhCsldN82GSisUrd3P1nvWIRZD/b/AzjJX"
    b"/5E4Sh8pkL9c2lgY/zRfic7y+LQrpE3VolZjU1i1VdFqHEq0up/C7neomhcf0qZrZe1Bh9wyOQeHRNUWO6VNvn6yNjkf4oYhirf4PROehz8lar85"
    b"IcLAjh9wVBTGNkPzJihMdWNjC/y8ne1joRUwnOV8OO8fQcM58y98OCvmz2tqumn2DdCL8qDWDHNbMSI9twrA//sBgK/h1EbtX5nvBfB+1UH+DpNr"
    b"v998L4H3V813X92+0IVKdGI3hqF6BarX33sBBkY7rminoOryOfPnJZ4aCzEL4gpbvhXQpVt/ajHmaFKi5RdDRj1RgGjjmvWuKMgNFwtUWn8Sy5gg"
    b"oUfPDqcerXoBe0TAVe1ACn45FKI5KgGcBEjrAZKedTFBffgdkeCdGsvhOsbhM264JnaKQqTLCFVj7AnMDCMDY14o8LEvWMWfbiu1KL7lAiDGckMm"
    b"hAJFbYbr0q8AMALIJXCDIbhBTHqUaO5jh3A0Ju6ECox3ALrhauvE+cv9wbsYA4gf2VoCUyLfxOekQNH+oWh7tthE3sSDF/HnwIv5MMHrTHrtVrRG"
    b"WTtguJ6AyrQmGRoMaZ9Bz4KlHeEJhuv+r7BPD4SLtiDjwMSoCatlbBpWRl9YZQQLFtII7UNM/jXmLO1aIvFh1n8Ds1MUS7oM11DM2Xc9Qk8KYAbk"
    b"ns4ovDOAY18OTeOYL923by9MIYe+xmzakp6mXYSvkS5rzXhp02RLVaTr6vDQqsiDtrlhj7TJGjn8YST2JsSev9iV2AXzAK9zw9lVEe9cqe51nKWG"
    b"580/JToXkFmb7JQK7HPfFgVpLCzCg3oe1F7Upmjv6qtOG0Z9TFqzk0gWZT6oP1eAK7EZX48UmO1sLNM6dImaelDfQbHxqi1zBX38DfAOIOpWE340"
    b"BaMhD6zJ4/ozmGlskxJpsih7v8aY9WlggLR6Y88QLAS4mIGN4UNx1beGUXSoLhaeAdhy+h1Co/ovTTTSywpM1H3gS0KngQcw5VULTEbS/ardJ6xK"
    b"Sriqcn8BJQ1XkHIBNdYvGcPXko+vpTnn01q68k+wlmgRKeYUzsZJvPEGTuxgFnfALF52fnoWywH07wC0DgINjFMLBJ/H4A9EPmzR3JcweANNdUtZ"
    b"vSGtj5XVd0rr4464QqHXr4C2Olql+n/RsM/yBFuI38LYBrUuw1WbFAUc0g8hTtvWM53B6HJPoapNxemM7gcyIY3NDAIhkUFs1I7i2yEY1LpYKIQd"
    b"LtRHw7gCVwgCXFnTVS0eRIY0mqCHynG+CxRO/HHWPHJLhmCyrkL9XxcS3fjyH0g34jBhZThX0LhPjlLjHge+NVCp3yc9HnfHV3WLoVsMl3gCUGyT"
    b"XruLFkZMmq5zWH8fLfQmyx+B1BUapr/6LAy84dp5/MxCyf2ajuR6zq04H/J8WhPfhz4WHUu+iIwPsHQ3s3u/ZxFY7ngQzRYqbNCYCmJEOdu9tSgk"
    b"rhytsNw8yKHUt4VgDZ8AgO55ijGmHqoj0uOehzjSOR6k2YWw3iITj8KrEW6FyG7odNE+uQFFIcP1BZRAlumClDHv9E45iCma/XkoCGl/RlA/BVDJ"
    b"upTs0HVeL9khRVSxRcMUJioMB/ifsCyDUUgyXGsTNDFyUScOViHmG9xTCgv4nIbrtgRnMqbI8Ph5hMX3PINY3MG5err4KwrM6yXmtBKAfBgKw+UG"
    b"GJFrRJ+0vhk69uPkjznZqv0Mubk09mWSKtIU7IqeXixTXu2hLUFPpaLdDMg4XtiLtKVIb7iAo4+P4iHiWTPCnYr4GUYwCRtXVBUpFULjEP8r9a2n"
    b"kBCFbFpL8nsEWa/y8LUBsOL6Hd8YRvI8yoqD5QtymN16Gy6RFig5AyZVy+ALfXKqGXqp+VapX34Bx8FlfNjmDaZhu+qPOGxdUoHZ5dqtOAKcDnBY"
    b"vxmNKyp8NUzVtLeQkizHFnXrfx3Vi2IuGZ2mmC+NTrEVpJivUy6zSPlok8J36xq9xpEE18FrkZG41jAMpDzyjfIsoj61n+nmZLTjAtWCnoogEBsU"
    b"sFRg78z+K5c5LXWeVsxZMP7+PYhLyz2VsFBAhnnU81uI18e7sXi3fik8jW2Rb+1S3c2w6OXXcZ3IY4/JkRX5ol8KHJNXrRguhrNlNsXtl/6gL94X"
    b"qD8mS+u3BkZVDQNpR8buQ2W/JRphX2cGn+PBQ2ZwAw963ubBBh5cbAZjqIBpSYW9/N5v+3IqQK5qaWwI5heaWj0SsyX82kdlWpeudhoGxs4alSIj"
    b"Gs1+HNIDRTEVkub1x1mS6tdbeF/HniOrvEHErMVm1jstfHRRkGX200VITPSR5yQm0o8dNuTIE/dALhg4XE5S3XPAO5n9bSr40ncVHM4LPoMFpbrw"
    b"aezJCxzXmL22CAnHo+ZqgyXt1xZ5QPpehALtIo8befQJ6CEJWov+idRh2Q1Y/re8/Awsz3j5IBXYB7mD5sQbrlIoEmRPU7rheuwzIuVF+8q0w4br"
    b"dQilmsLsI6kXiRHf0Ys/Wqm+44VIT6GCp6kCqe6PwKhb6jyo2uIkwusaU3vaLAr50Lf1FGE26lFqxtOfkHAm1d8BhSOv8RJS3S0Q6o0OHJNwgn5L"
    b"vTuizxkOLeUAMdgxkuaxbhAUDLIxNxbysSSUv9h9RgtULd2CIPZ+5CfExOrfAbqSLvUlQIQGPcob9BokqdpWNbL1skDRMRWQ6SjMhn5wjkC8eTcu"
    b"HmMbJJf7vS9QoZp3E48QvFxPO0oe+4DRNpBYcg/iYgUSvQpYDK27+yykV3f3WUgbd/dZSC/t7rOQXtzds5AUtp5WkR4YnqJy6jCBNMpHiSRwUrc4"
    b"j0hdELLuRELXzgkdUhfisHPlWzmXrTdk6fFtsrTpSo/G1wW8+z2nobr1qcA3EPhFKnAKAk/i6IKQ8W6Q3eYpx4nZNEzomYmGoTxA6qL2kf58DpTV"
    b"tsp12wB7IG6LRLjfrSeH9iUHdZ4Xe82/3NAPCf3xYPQFEx+OypvRwqX/s4Lmo/78rw3Dv+Y2z/UADFL1ImiF/Jq1d9l0mb+aZT4FpoO0Oup6DBiY"
    b"/sEwagqW3o+ljZ3hJv9aABmo+0Sq2wyZE1eepvltvxRYPXKUyMSt8GpI9R9+TQl37cWJz0vQSgO41/YK2396KckJj2HhH0LhxPO8EMbrR9wI7WEO"
    b"bTtPGE6lm/QUtHG9wvZZHNqNWHgYQnucF8J4/TGCpnBokzhS7iGkDKehnegVtg/m0M7DwruhcCIXCpnKJLMXSmkJAOUKqe5tLh+semAEMAxgG4JU"
    b"3yhwVgciZWZa3kAJ58FdIqw/kByfP4ySiwREbAUBQZxYtWKEEL4cGbvHlIG5mGK4lh8metc/stzjEcOZLVPyRYET9QKsEDkypLRkErpQIVAgTxku"
    b"P5WTnoizTBRTG93bV52C8s1ThovaFDeVT0tWBX0kq+zDXLIq5OvG25/WzaBfc+sBqqo7e/0Rs57FxaYSkaOqWyQ6KfZPc2ZsdBl2djxxph1lWjMw"
    b"6vYWZNSv0SKVpbyl+UUxWZvqhv98+B+qapKqzXaUgaQfBOHnxa9ANFgzdVhvve5lTh+0KSBVfU8au6QD/g/DfzsS51UmiRybj1PyGrfRwBobks/1"
    b"q7x84pK4Hg/lkuoVBC2sP+G2y1YmCpsVXCajRnCpBsndszRQdR6dQNV5nNhjpyl5OB/1HKDF+qiHLE5j6zwd2LOWKTmiScWaEQcyQCYPX8xl8lw+"
    b"7A7gSx+gWGWfy7NIBbywVMCBwfBMccLPdDdW7yQdawooQfMAL60IAIQuw3U9wIDqyL58ZrOQMpZLY0VprOrs6YIMSuoJ/RmkDE31sfuvSKdwyVJ2"
    b"n907FcZaxFLVVAp0upBTZRmIPEE0b2x/n9tYtg7mw/3aYCHN3vWXMAB0GRGC49ehfoRfL/+S9E+kzIQ+tVsRm+YQYUay/KoVNdqtaa20r1yopoT0"
    b"aL8+0mBvXEGM1mSU0yu2cTndCY2RNs4fZkri55EknidtPGQ04VIs1Md/DvK2SzxEIegLF0L0OYCJ2jatGTEC2eqqlcNg5b8Mb/XHQJloqT8krW9i"
    b"9iMFKE38avB3SBOraZXk/r2AY8IyQLqf70RalPiYNK1QFVCitwdZBBJn9MVHUTVYNiMyMQZxVmn14wCl094KAV/4/sQjBH2pI8hWOrm6eQmhN1kv"
    b"l5Pw9zdR1g6oMDOLhsDEYevXTDIQ2TH3YBefmB6GOSmbJmboE6RSnYtlErtsMPDvTYAz2n4tNCbkgU5dAy8t9kGDuP1cabGPNV8N1ziQ15NMAfWl"
    b"QmnBKBEbMHvNEBzkm3xrrkbNplzWClG5qQTd/j7A+7FFqiaXqy1yhYNmW/U1iPQiK6o2A9aBXFIGyAoZCmymmlCA1roMQuXcHw9Esu4qAuHcnMKr"
    b"YDQTN1Dvc0svAmp/x/nIKi69iFjFQs7f/r29t5p74iNiEdaLiEXYsNCfoVCiBDL30ENVay/al8B6z6aPDb1YOeDqEUcaV39B5mtAp34ith5UqP2A"
    b"pxsauSJTTcRRbpnqJplsdgzCUx1qy9TzBBoEJJNORdurs46zSeRylP6nwpq9Shq7FOjjUqCPS4E+3ob2qSN6zkBu9ihBy5MxgC/ZkwPSlDHuMA0y"
    b"p/Qvu0gBQfFvP1REBEPCyavGqBhFYekdA7gdq2mASUf0zQM4cv0ijVz/zCTkeuNn6VX/W45cDcI5Vn0vfmMarmH4fp/ZY7WGsQvdCYOGDHV9DO0x"
    b"6xvfnI3mpcbwTUFkNvYFcZEU6UJprIU2LvS7oSrKVBcLFWESKbGzBbIduYtiLFjnLg3WFS6dUFOsGDEl0mULJ4tiySvexFb1Mkfn884cf5y0aNMO"
    b"3UQLI2knRNUyiozkrpRVtCRtT/sgo5dE0Utq2CAGijqTI5RI3LJBhKzJ7EktNtzRA7FWNZrVyGlbyPecGEpAi4Hdyw0k0FXMF4RJmm0j5+6lB2ko"
    b"YEAaYRQygLhdFnpRKToIWkjW8fDmJELuYfOzMqgPlz5usnmu/CM+txW1EQVK5HWZunlKM68kZr7br7Vo+1Uiv/0z0iiNe2eIWOVyg4PyHf/b8/o9"
    b"hSLtZGBMbyQl8mrxSRtblJY4pK1SxsZRx3cXHQPMg8rlzUMssDRduXm4jRS6DLEJa+CN/7mdGl+9HidAByzClplSPREp9poH9/6Av85qRjRwLXxT"
    b"FOoOKVKgncYAl8OEoHYbEsuQx51SNp91WkBMR+NQGOSvCdaae4J8PXXjenjbiTpdZ92h0Ox0nwgYh4NEN+rq2paiOYarIg3uQg5uJGT4CvESVs3t"
    b"edzQg9D1W/IINIEzXA4oV3QsUN8p1dsAp6istLr7NIntun9Ajxn6xQlkhg6NQgNLpMkCeH/XGxzvfYD3iN9LQVGsi4Uzi44lNiEEYN/9yAD9rm5z"
    b"pu1Wp/RMsromHjttCsC4LwE6VdR1BfTIz2xOf6lNXJpTk69EYjZYG87wUQQT2Vowf15i+adEQM/bRkbr9vdTRutf5JlG623vk9F6Xjy9B1LABcsE"
    b"JAi91juTcyZCn1eGcqLlYof01xk54c+S9i0YpbVDATKEpjNNilYbkOk+yFTfGS5FvjqAS1juLSKxn0vQBMNyv3LDkHZi+qC04JsHSUn7G6cRdAc3"
    b"jSK9gQruUMjUVGhNr9ZKIDFriOem5GckQSEVRH2S9t/fyo1kgAdxkvpfBt6jNQZZpsKml6Sl+6fe4rL2d8niK8z0So7nL1kIz9f8BIaIBu0OGDTA"
    b"ruTzbIoP2MeP7kGa06pN8SlsSmFK5AEZDuRj53S3KbshtX65E6WJ+//AW5MXZNPytUY0UGitgG9Qa3JNit7i3Gvv0F6a/Y1XEVmhcWoJttiltEwp"
    b"6dPgXfthgZO8G6s3Qg6c807Czw5ziqV+NGMqsX7AowFski2g7ZezmvxsmsOv7a7tJOtY1gdsZo4MCbVfQHCKnPVFaKxce0IrXjt9/IG2fdf5s9rl"
    b"2uMbXxlwvZwVrz3x70XxsgYLkGV/1vbwAFVzpOVq7/4eS3eafxTyCZ0vpie0gNnlkSivJXO+Q17LEsmGNQByCaFJWyLm1mRpDn8u7s8VP7cGUzz8"
    b"GG6pQuyz/VN2UAW3117cx7c0fkfmpsMjsMIHvqvCT7mY8LcRZG4C/kYyeYvI5agFAApNvssKFUas67juzyEj7SDAm4O4m9BVuye1m9CFWOQ2XMf6"
    b"WUyE4/Zfgdt/f5ziXIXIud5cZ8tclTyAYI3tCPhPObhTVhcDKU9YJQW6k6/B2h0A7dKL8lBsyhhBYtMHXGwa2IhS7MCDRGg/IfIWN8Oa/a3hJD69"
    b"DQ99ERRO/IkXwnj9YydCax1O0EQune1vgvkzesSwuw5y6XggAN/TZALfSNvULYo2sY7Dr0dwOQh/y+kzuFaMpLDX+hjWFI7gzF5miL1lsqJDa+YC"
    b"l9fmAvmc3SnlhTyFvldE35pFMIAaWr2jufeSXOEqiaPe1oGm1X8RorTkB6NTHJjVLI+F18ztKfhLXjBMBbv1v6JO90YPS3zN1F+XgsYy8ZkG1Fiu"
    b"RXI/J4tE2grq+in9FzTnofMA0mKMSilanf0EYc2UYSk4WLI4C5mKgeb6ZUHNS6ABZq8cBozwWiw0fbgSvckdjFblrwHpCnmZjyyzyJML/WuIrt1G"
    b"vSjgvRCpFwewI7ppAakOatdiXeVBdGcY60Xm8xSvIBhdMoIDDpkD0wfmJb1hdqlQDg1v/pIVI8JeKN1TcnZMyvNzhutuRtoJhefwwqPifEOpGtWI"
    b"cv2GlAasX+ropY66HWcKpsFvRVwRYx41zYRk4S3g2AKCRUzoI1j02aoAPlGm7QZpU9Xe8q19wdNF6/c10uOD8KSBYU96DlP4BVKn1tZx5Zy59n8j"
    b"plxHKmFCf9hsd4JYSYr2y9k0x9UoVN+UjVOVodQfCqG6rWdkc/vvGrKwHJPqjhC4/kieR+lrFVy4kS5RWh+XtTIBN17r3oQczZliYhMieFvyX1jF"
    b"DAIT/vWqib8EEU6U6n+J/k6AvNfj4JaXad+omoGzWpGya5nyTSgGzW6BwRZWcTFNQDGtCpqubQO92nBdB6/1x0JhZG4VvUtezUta+pa8xCwZ9FQY"
    b"LonKSuvtGShXMhC9fGuhSaHSXjzxV1/ThIXWcsH1jj7G3Gb7DhANxZ6i2CUf4nMJ9qsQ12IB7Rmk5E50Jekog4HNFWlEHv9PJcQ+JQ5B5xI/QKrF"
    b"vpdqoP6eRvoT8NwyIrB92pfA8ei10V6Aqh9IFnV8Qe5XtD2vI7lPutXodIv+2hRBIDFGi+//KNJllya/nXVeFe1XQxVVWy4R9L9cwQXAESqiYYs6"
    b"9kN1r6EaLbj4xpcDhSltWbwr+deqiFcIjcDIO3rD3IwvBHhv1nnNGSI5dKQ0/TO25VpN8rmBqBSgfYua0mocp9JEFK356mu9d+6ry7Tb0Qiz/++0"
    b"c38V7lM9YuP7VfO7uDkCSMb3aZ/0HkwAAoU2UiyXKnCTDVEXhfBt73HXDSSfKQu7XpTZIxL/qohGJJybTh2IqZGYhWoCzqzn2HuVzbVxoU7hQl2n"
    b"VLcQQFfJkWtwe0Y8V3uO6+9ORwjlF2PbbDZyGZjzukh9+rHd1KVP6HX8Vf9pBidGCm3LFR0j/GikRcCF1ItssAiaMOtKqyDUH5LqPyaa8bRHETkt"
    b"8dHzZU+JyGlKochBVuvjM0xXKUTXEkTcQrICcbaDTiddaAP6ANf3KyJg+N1+oFXlYoo+fmX/n8o/ReqB7NgWvvS7c0ddf3nNpOHH9UXcjQMzG67x"
    b"IEon83iN42HAEsuBTcNIUMRaS6ozqyycPj+Xps8vnKTlXv8wqXpIoU3K3HrmRs4ZtBlauIdbVlTAViC/rSZZjplDS1tLEL+Bi12TT4pph6Wy+k9C"
    b"twZJSTJ5/GCiDriEuvWIjSgFKBqDg9oR3Kod+41hbBCTFu7VaDranOiklu+o54RKOWPXCUj3Y8SkQJXkwjEOQUmLaDO3RQu5Hx6atchXRTtetA9Y"
    b"rrzZSTiTFEkzHtenmfcKnDssJqpETOFSPTwJF7mYtKMiCZwhJm2MaQFhg0j8YxruwDcHBDHhgzfQLY6k+qA766naNPgze9GLnCGFKCe1v2fQYVD/"
    b"/VWaMihkHwDBImUf6C7ap093i6kRIHVaI+6+/Jzd5s6jXwoWMl2H800viW59osilmXFWYpVojaW9QCVtL7j9K5oKXx1ORe1WbOictJNNK4kVotIi"
    b"kyt4E3e14WK3wmQnktfhIC1WtVCE6sRRzdFHZpBpTsqb4uDKRspFpy84PUtIqUPulJMVoqfbt1FUvDMcSxajLBo5ZYTuQGIKPMMApdt/rQXYDSp3"
    b"iqS26n+2cyofwH0JZsXXy4LsQWcwagtYhPRWRmyUCBQM1DCiJER8FjsV7UFHsj/nGlgm+X5RJ29Oagh2pvV9tKnX7wsNQx3gpEr7x6TMnDDVfDvf"
    b"1U4eTTsv9rCBvgNmp9HCPkJ7LuJWK/30aTRFgN7LrsOmX4s0MgfarHgfdCzpbzbL9ChU0FN2MsHSq1psy4ApHj5nHU3onayUNi4doGh5qenJgCIz"
    b"0JOxUfpZrOmc/TvvP/av7zxBGV8ZovUehQ0Jik01hSoqEN1oRBnLOzUCNxXENsV6vbNM7ITZQD+Yyy/Azs13LHGeOeaKNlJhU6kbn0JbQVBKfrAT"
    b"dFi1NLY4C3tRNUkbJENI+mmsSdl7VDEaE29+axg7sbdNmLNJiZQKgOlN1Ddo4aiqyNUCuljx0ZEUbS8yu5NTcdc36YBuZZpFsLcIQ3am576+TYmO"
    b"v/AlaK4UOK5EJ9yIaKWUvrM0K22sgf4arse/5dpYgtx4Tqgk4+DQ+WElmyPGB5psiIZr53by7nJqTagSH9dPfUPmqGyuos8huMf1aoNvSZteqT/f"
    b"jsYTbl7CPIl8srmfQeELyBYJ5d9BCh+dMCCokYjwc6gCdAbAOloV76GLBWDhLMXYU3QsGB0jbxSFgLTxksvqDqna50EpYFwPyOjX9LhumyS9MYh0"
    b"62qocXrU9hBinBz5pzRZemPWGFLxb0IF1tgGGp9R07AW60lJTWlOlJLvKqmF2+SUoPRhR5rHgLT7xHaR+5By00ILsM9Nr5gK7tttZpooco7YQFzr"
    b"UXP/E8QIv3ZcO0qu9iro3+iA6arZSKZFGD9eOpRFoeOt3KhUwYnhLR1EDItXplznKrnI12S4rmpDM0JH7e6UGaEDLbqzZO17fXcYChXujWn8CdXU"
    b"TCS+L58yjC18L+a46XJUxjX9z15Bd5zxTQBbNv6BeVfjjGhxDEVzF2w04w/y8J9eSeerQd8D3LIyXL9u/V9aRv775Pa78E9pt9/zz2zZQf3v31LL"
    b"lrxMLRubatlBXf+mV8tGvtIT3w0t+SX0h6z7aFdC/NMzIZS0FJsLamdisp9smYnP+XZQImnQVpGPLwt2EICGTqGx5INmUQCRPDwq0s9IBgLFsPpc"
    b"t0CKHGnFhk2lTN3Q5+TBiNcIfbBQYTayF7FcL2ZrICGBDWpl9uv+DWHN5oRi+SiH44pRjDGLoHDver/pRpBVUC+z5/+bjLEJiGKuJCbENLsVIjVr"
    b"uiJ5Mw0Zs7Uzu35MFCZrNtFwDW6lks9291T0K4jq3cekpLAd+sECpDqhgfguT+bc619UBOjV1wbg32K0++pR/O1pJ2sE6NqlInJWReunRG9wKFHF"
    b"IeVZdAkdI1kTh9FjL1Yi9zvQzn/bpUS7kDj2+UPB1DGb4Eftl2MmBmRGZO8qkbhDnwZAO5vEUO6WfBrQPbqCSMsQkVgL1gXsEer4vhPrKMTiGnCb"
    b"qN11qWkYjWN61P72JTwMQBNfjT67T69ccq4+eUfTHkUrFbame5eqT78kXd+uS3rVdwbsm88J+0PywbSvPwv2ZwrfpLuQ7G2ugYdTjuLH80hSTaUv"
    b"4ekPptP35vX0K2q/CwFDEzSxs1EMZdMA6tm4sNKTRGOPB2qcZAOQuYTETgTZ8eI2fUs/LquiXK6XQWDtAaDaPt8mMTLxlZPoUFG/DQ9h2P8IAVx2"
    b"+nvc9nW9/nV/CF2dDT9ox4BGPvM64eVKeOhHixD1wmP1bTw7qiXzePr1mP5wEQItB6DI43xXGGt36NlQva/OCF+rK7mIBweUSAntbLfqQ7kxJj/I"
    b"mun8kspAsLUGWe6+15A87DXsfwFBn+gCkQKOOyE8NbUcND4YCSCtm9GGon8DDVrXGycLfWu7mf3uTmSRK3N5YR9aZec3Ga2afRYk6MXZ5si4IxOf"
    b"gghLuFgfCYD0aSBZ6pfCSETGPAzxAnRjMuQt3udbu0d/IhtdHQ7oYyAna0o+wxvwIDZgXd/1AXQMhIfSyFExVIA/gyOnYDqpP0TW9BFQKGnXP++H"
    b"EDmpU1k7PhNDYbHgNvbjdBQk4SGtY6uiVbiDmi9fK4d5Vxw3zaaJ96msg52Cqa/fF5ZKXctAJF+ZWRxL/Bsqik4yQEFZGgAWOexi7naejR7gNKiD"
    b"DNftrwKlOoDKAbLEvxFhambvwFToE6DOnqSf904qP5VKihhi+HsA9ApIK96HaVeeoq0waLl+D614+x/Gcp7ZP5XHcHVsgYkxQvaIYQ370mC3n+6p"
    b"MTQWSt7JS4azohUiHiFLDkrlNVx/2ZJqeTKj+BCmwuqAWV6GLuvyvDOcq1K4QWuGiJbKuoBUseN4ws2u/4pk+Ba2X0EkTCMakqlEhLsl9KJ3zH7e"
    b"l6LwJs2ktyW0BNu4CFZBvABZAe2PA6JDpF1hHyZLYJm0FGDcDsN1U5wPxqcQub2ADPn7vzDTrjbTtkNkM0QWxzoU6a/D/wyvAMn7YSgXapMeB3HT"
    b"t7YlabnCXBIpWtqHJuQHF9ibNyGdGR+BR9AK6g10t1uONICuJuQuUQJsHdpTgUUGEE1laZMyKCBtqsgAUpsfYLOuyFGtrQE8wMTkHL+3vSabzXBY"
    b"G/FthGwAXsYLAt4dNR/xxeXAAXPiysxv0s5jskezQjHF2pw80jN2tZ9xR+VTckOheVIFia3heo73PGyPKkN2je30e/z+0EwyYRiuYAx3SYOeWcX7"
    b"AiyunjwQHN0kR1WDxUfvGN1ijStGq2qF+OPF+4CqAHOBV8XayuKgrfTvkCMOoQwyRXQxfALtO+u4kQMbgtvZuKZg1Kqd5syeYiCklwNlU/L15wl/"
    b"aSIdLZnItZPByMTJJ2Dewxed5IatVS32y09wKhrO3DyEDlcyVJ+BPWfgCoL3INvjZ800xZtiSJHMfp6BaGn+c9I+9yJ+Rlmq+xFSl1og/q+K3J0i"
    b"H7Dvd8eJ6D5/HNHt6U0gzAz5Yh3EP2GeLDlBeMMgFE4wOz6tTZo9Ak9vUzgPMG85vJIYop+CPuoX0E526HwAMZ2Dvv54jxwyeROal+0lx/kZ6JSc"
    b"gPTtpP1vF/KWhlboh0gBoQYKHEoWNdCKDRxGDezqMBsYVURsY+6/ICL8acT+KTyNsJPlftRhOpfoldiyR75JKbb2lykl9xXM6XoJZNtkP2jV7zvS"
    b"rSrgfNGJayCf+CJoNKDV3CTPVthn0NzqIPsIyKT+M9zIYlNswaj99pcNI8BWOFRrTGbTc8qsXTK7yYmIz+4ZpFqBGC88DPijw1NHUSCysEMIsCmg"
    b"5wZaZZbh1wKFLYENCsnA4YagtjAm5QXanxPDY5UoxEOy/hbUVrwvGC0r3DxbuDvmj04CcW/kG7i8ExkWZHvXquxLZdxxJX7aitTHtl2J69dGOkQt"
    b"0B4aiMGoK/53QEUrKG6BA8lMaZNtO7zgeI4BMIeQZoxUojduKG4DPfKVFPWR6pdx99F9Y0Tar6j/ncDlRRdmjl4P7bidcndxAsbKWgPFseJ9hkt5"
    b"PR19o+F6APixFugASOvGiL0BWA3XhT0AxqW7fOTbdJdXpLt8CcEM6Ik8alWL+kgmkLMw6OR7DNezuB3O7AUIX3voMNYxAOswbVOxl81OHZLqf4My"
    b"dOm8QaHL4XcY8IkFUyfUTijBaw7Cw1hZYWmwxBEeqHiXlxSGc1izyuZugzYfCv9QYTceoMr2vZom0NC7J19N9e5vnt69u84G4/ByOmdP76w9vVuZ"
    b"7t10GCN9Iio57FZd1YaBhGO/xYQ3FLGGemMnHRP6p92qG66jf4cyr1CZpiCoWNUqm1OissXA0B9UVPaxPB+U3lvlubc2IV7n38ixGCiGveMIQH71"
    b"it9/eOkTeO4WVnUIMBRF2zKn4RpF/QvAQgiAErseGWVMKcL3Vfw9WpbPw+uQ/QfyIaJDiR92K8XwXgxjURxXNpM3ogHQR0OguKcqRfLHgUHdjU0A"
    b"AlaunGyH4FNHiGAU3oqH4IpArQHCsX0LKjAQvgDCiUp0FkbdbiAtV4dHH8BfLObajdqzIF9T+hn5DETDeEPZLYJQVWp/fYNhhJcpC3I7NpD0/Bd8"
    b"WLfXltLEz2/oZ8Fscn54VnBco7RpxiAl0pivWPdKm+QMJZqzKhjNAb46yKN694by2bScoDcOHG2SwxoPemM1DshdkPwQWAgIUbYrYslBkQc8wkP4"
    b"lr1BTGbAE/ltZGs+WYV0w05a2AWk1REvY4ojCUy6NTSIs+3cWZ8Bafv3FVyuAxgn07rc2oP6m3aUJwFCv7pD4UzlEdeFn5kEl+DXt4Uzm+1DIE7U"
    b"D1uBTC89jyzj1DL9pvMpkAWi/iMQnzy6QTT1ZA5/1cQPkyi2HgzZ6vaFc/SrzycZds556A6XVvNSeV/GvOxg+PZIt7j0h/oY3rMCWDF46PopSNVv"
    b"vIAEf9SEn8FwgMKhy6A1xVXSvfbvozUOFOwvpJX2u5Mk1CyBBwaX8OBKeDTbVfgVU02gxaBPIiclU3ZZZBJvU0DrRsEWhJaEvs5GDRgc+VoM55EY"
    b"qbBdQEMM1zMbEA1neSrocBZnqItQRQiRvA/i2/IxHO9gtLIM5CZ41JQPF7c1FBPwUKa+BFAoOUQfCmFQTzYMo2gc8kx96Chz7ArM+bdSIo7I8qM0"
    b"cwWJ2W7oz5Yh1FK7vm2IyZTMuo/l83Ciw2Wug5Ou9JwO0D/Ip0Cm/hXEJj/rXdc7kKR/4Eo3YCfpxeOh2qbIGHwIRB8cNyrRFzw+PLRR+1nMjnO6"
    b"+TyinrdsIkuhje3YNXYznmDRtxpIwnDZyw3t0F19pAOZaxmQhMeR27Nfc9+Dxw/gFhzbAWzBcEU2cXI2QYnc5imB1OhhSqVMQRC9cGslCFJ4NKrb"
    b"uC2tgCgLGtWQNd1CoOtbbeYOmaLVYzXYEIqUG8h7IBIDVKhHd3B9TWZPCfQVA9WlHAbCB89ZfINvyUZUA9DMgwepcYsJ6HQHubIarqxNXMP2Ga7v"
    b"0RiEcwGDQo6oYtXjJNw96Wm3c3cEeHA6m7JpDP8zqbYTn4ZHcoC5OZBhuK58Eee7yQECeU2ilwTep+xKXnbZGWW7/vLdZXtQ3wlMuE36vZ/FA8WH"
    b"/GyfXNtxT2jhIrn2xJ33LFT9bAfrKG6To5PFQL926fdy7fGpC+8JazZPoN9egGNj3TDgDm2WJyc8R4nkDn0PBKYxHdcaEohL1vdwp10QJsYyRCFU"
    b"MLESnVUvmFiNj/PtG7q/AXXRvdSjbEaRlvQb6Q/xxYP8zL73X2REE/2gm8BrMhPiXocXurnBH1W+9nYsvxCbDQ3xM1TIbKlmSFs+zlqcHegXh7Jr"
    b"oUiLPXSIQ/druffBq7TlX4OkyE94xFyIeBXdvrXhN/K0oYvvh99hixcDeLFdiX/kVvq1k1OrwkB7H9V0dVN4NrNfBLkjrY4W+2B4QTTX7IPgTe5s"
    b"codKIq3uFvu374qCnRK+hrcGQbC2+0cf8HsPhPMJkufwhMOAIrnvQapPG77vXc7iClDFCdFcOec3pQyVxbFSe+xTaODjMVI1G/t4W3Kalo9z6p7N"
    b"/axR23zTbX9sCO4pDO+0OFFUzlIiCe5iVwGUyweY+tafUTTk14aA9jXK1JJAech+2bxOpNPqAIUQycybgu8JkbwOUOAtQBedAqyzcPOCxXcfxiaU"
    b"0KIAIQWEtT/9nXeomm5mQffq+U1n0d60zExHzo+XIRluVZkeZEf1S64UhDJ2u6OMXaWy+SVl477snGKrktlKRao/To3AYQJYJQk8z8j2KNY29jnz"
    b"77AFvR3SajS1Q8CBgcif0UNi+Q4nKDm/5a85YmgoJOeo7G3VupWcLo12dEn4MaSvWFF7DfYpXKBEJt6ON7mERqDfK7zpR64gatyfDwRaB6YOw/UX"
    b"EGVubrHGACbLaVKtO/Uri9Fbsj+mQnwQJcRdbFCTyqb6VOtbtDUM7wU00Ibrqb8B/CIoYrR4vdLqi4FwJt5AohVLvEY2q3vd6rjPEr8hF8w9Zda2"
    b"SeneahA3yezu4pUwUO7QtaDDQkOvZNtxYCCj4tVrRmIeeFk8GHM7S+E/3A9fc+A1J5RpNMqgc+/0Dgyj5dSI4ajGoHxkQpMQcjJbE5QNj0T44YuS"
    b"50WnitBXWZuq+BHEX8Uy61bZaDda/Mwqe7uk1TcaprEdRU4QNecUquwuU+xMi5yIFynd+A5AjGrA5GVu+aa1Q4LRGeKa82V2PBgdP/ZZwyDMQMtC"
    b"Z5Mt5JGljdmRI9I06Y26osoaUZi09tGiangGx7XLbNI3+3Vtkq2zyRHKlplFjTTatEmOziZnr2BOoLitLDrJ5i+B2Q9XdjZZQnP82jRnoDQ7pKoL"
    b"BijWt7+jCmVcu5/N/EbefxTtGZcwC5tmU6IzHd5mAG/EA97tNcmkS9aucyYlMtrtGpvMgHq1SU40VI+Bpjs43PVnNL1RZuXf7D8qazcMwtXjDI5r"
    b"QSEjX2VEF9xo9SggH/8gk53B6PC8Z/B8h+wIsrYeqHVDTKhDOFRQOH0wIGWQT9bk/P+SEbPt1yHjMDOjChn7YUZ57aP9zpXRLTNBjcRskQccglmJ"
    b"R6obKiKiznT8r9X9H7fruzKq0XJb37ZpM3ib0tPZpxhMJyGMmS3/f8s27D9mCwJipbO6mSU1LGrkqCjVJ0AiaDq3LMruz2EnQBCtN0LjovMN9rU+"
    b"ohCFmEG/AppdCerFOmUB6FvWuLfatsLurXasyAD5+e200bqPRNprnwHWzV60FLmLgDC249sKtPTWmzIqt7P0tVsiiQflEDTZU3qAyN07UE5hHfqh"
    b"whSQUg4knCFH2oykzc8UG8plmHO33n6VIJxpeTLlD8Dpm5D+c+oPk1SdE2RHiPx3l7GOIFS5pBA5wCAPrHrtvOQCdcEUZ3S6gUazHE2JDlujWuc7"
    b"vHfZVqjeuxwr/SqT6CQGyY+TQfgJLpjsLG4LWkFY87PrcvzMGcDzgoAcOcoCi+ptDPVD02LjINnbVnMMfzLqO8NPJAepzObBOtQFwTVOheWIiiZh"
    b"LyqQJsL4VtJ+AFKvufPnNflAFl7kOQKC8GHug/TmPsCBYiBoASnIblwK8nPUBazbCXLrQWI0klNxSnmi5PS5pTzVCcFCKQ8d/n0+CGNyOYR9EK6E"
    b"cLnkXIMWRIiqhCjgp6vW8WC1lKdxn8Padfyoal0Jsol+UPWPQSm/Hp6/AWSZD89nITwbnpukjYGV8GxR2SSfyYAmFQS1sp8DMQxqgZfoPhdFu/FN"
    b"lQ3ggkFLYA9KEobr9J+RpZdJSvFOfUslibLY5Vv/G19/0rxw7RSweJWQEOY4APrWXTn6Ty9Ds/A+P2tFN6YPKd98hxzZaSgL5jgDbGuAfcbejj4A"
    b"anjOm2rUxvzeYL5tRSY+APPZO/VG+AjQYGd0EmSxrSqL5kSC1h1JaxnbLrN9ajRnaBnMep7MZFupuGIEPB2lsm2ly+8tWu70e++zrcwOeLf62VG/"
    b"5G80GpVIfJD37ZodMmukw0DEuMhDDrkX5EQGJkuBGA6dDHxdcsIY+elIUjPe5FYiOWGKQR3NgP/pzrN4nf7oOC68rbV4xJReKHeiu2sWaTWhXCBh"
    b"QPxzHBTEZcUPez5WkjI97jwL565rPxPn7h/wfwnnnF4M9UU4QiQWuBcRrwfhlPwy5nOr1mmOMuskB+S7HeL/dS5EVLSyTYTHhIYA7R0TLfvg4z1/"
    b"6sHHi+f1wUcUcveqmogDG+ovMwUG1IJLWdWyVNp+PbfMge4eprR/ShpbrQMdJu952vUBDbP8gFRAXHhPlbSy+gAgcXGnXtNlGH4mobzVJtU1Eg5P"
    b"dQSjrvBTqPdNzWc7/KCxDFXiuhteVg6ob2PvshOS/yACJYDI0IxGk5vkmdwkrw/zDmpTHXjGvof1/ad8w/7HfCnOzUMe2btXqlfRGNcMHUQuQjch"
    b"0kboHl07aRiI74W4KioVtg3WBGK4W2UPFgC6hwXsTDm8BSD6rnxE/Hlp28dsug7QV9nHfqSwg/o1dHtcRWWPTUofx/PecVbeATzvHTxvzx66lqef"
    b"xLvVvBUVi/vpnxWQlawiaUFcus6hH6J71yoqevke9N5j69a3UOFlFeHx+ktUuLwCVaeLFHYLyMunQtkK248q0uDkMf1HaWBppVrfeBHZlginAJ/u"
    b"AHyqJmUMVv/NDm5fUrRyB1qYpheY/WW3lugyD9yhl1C115cE2R7cecxDq5O1vLI4tsbPFatC8iQl5EQ+p7MJnLlWcJ4EHBZHxUf7c2e3ozJS+R7w"
    b"hu5I5WF4dEQqP4HCiUilLkQqPxOwkc2+AwI2UX/xol7t+91FZvt+cRFvH2FEkF3vRCRvRgdPIFxWpTLAsvQrvwTE8ZPBBq0jkds8hbTDUg1vBQLv"
    b"GV/EbJe+38v1gkrAIkCVuwCLFgMR+JjrA0FNof1nxdyAxpkGOnQwUtkK7VEOQ5qu2y7iO3sVQCvoJJv113RUle45ToL+R2JQ9Rxzvf9PMDdceAbM"
    b"l578Tphp/RtYzO1rZgH7i3ym1JaS7nhD5P58W7iMye5LkVxFuixLgRfKhWieuUpZUG4D9MpTrDNgZakF+vfowEByRKfgDA2BbAUKc/S6agKaUfAk"
    b"2f6U9HraNJIYiWJ81Gt9nBjDkTeZpZSej8coZzrQzHwiOsk0hRbHkp07Qf4BATLygE1YPji4AHSXBTMBR3Oyggts2WXWuGqNNfVZH6UAuvbamZMn"
    b"Hw4NqL227Hp4Ztdei90MjUoO1B+CSiPLCoUVDr0GXg2lkJYGuVTh4riV7kZcBoDmOPRyClQU6CdH8Pb33Uvm/iWr7ncAuoAYfDwUxBGAMfMrkT2G"
    b"YrSsmlAihE8q0etF/S8jBHPLJDQsyDKU6GwRnT2uqSAnI7l5igPofUbxIZRT74a8yWyEpVmaJzmEvi4ePtPFo8dWjQ5J7GAIFmyWXoT1REYLzZMd"
    b"whk2bcNV8fvU0TaWj7XbRnAXJxDKj6VpjXc7zGqkMUuJylmgH6x1XJ3jDGeDgl3XFj5RHGsaGou0gjRA8/rh7F622o2jTVttXsUZtlooma1/OBpP"
    b"jc3uY69FGC2j+9qQT47mN12a5miK+4Onb56B5o5dhuF67QlR0D8exeeH2f/5D1FY1xvfgyzulzZtL26LTMxvFQXLQ5errF2WNiErsVSBNvCFGtEt"
    b"QRCxs6sCpY4wiH2xJnxTJX8ruj8Bd04OMCPaq+RSR2g2FpWjPvG5/uFPq0AaD3saRMEwqqR7WpM2SHR+IUv3ClXS1QtaXeHPlQVxkAZ9TVWydE9b"
    b"T4q8OJNSBvlCGVgGLwZupP2exE7aHPjlB3jH61n+Gug9G82NvgXdfouOmuU+ge+tjt4j2/N3JoQzwzSec7LThf9b/tT6HR5pJv8M/fPFZAvXfy7y"
    b"Z+YS/hx4P39+LPbZXyluSyS+7XWhRQpe7l3vo53S6JDiYqRLDI+EqAo6xD38CazJuyOUoz9bjQtyuO99MQ2SxoPl1kOUvqaabjypxWKRMffhSW89"
    b"xOPef4/iFlJcJY/by+PiaPzVgxgXGfPae2LfccT+K1GXK5u22ftniULi1mrutwZ4HRqsRCYKCDRk1+uX9WBp1PVxFpV4z2Hug7xazXGU/Djn9MXn"
    b"x+aejfNTb+3J04f/I/3lu9vnq1uq3fuHfSgd20s7uLGf8TtDm7jPTy8fmNyJe0XBlEGK2/QPbxYEdDx4c6sosNbIkWthPofuRbn8gLJ/B2R49+be"
    b"zo/M3n8vLivQV+VouSVxmLYnittwjzexXzBpY+6R9lQdhXSc4jQ6ehxE1qrQUUkFRmUXDAduepT92rzDmXyaeLzhuv7XnEANgI49eMu8Xz0i/h4t"
    b"vPrjqQufgc1kGq51wF/W0WFikw5dtJxOnACGJB4kJ7/1qY3Jgh76ByxnD+10hfIMVz2yKNbK9huu7KdgEHbok7G1UNnHvyL/Uj/w/nyQYJzm/nI5"
    b"CPOHT5PbOMgB7GAASMc07Al7krd54ma+JesIFysLlAmKtdXchPX0bMIOiWxGN6P+S5yRzXh6UwhlQs1tALY5gIdLA8DvAzo83bhJDU8QogJdDbjb"
    b"rwXe0gIHgtGyt4JRzHLjASVa1q7jkZh1kYfcQqgfTjkKpuW3NgFQB3cF3mnOBzu4amJwDzk5/gmKkKXzEftVe3AUROaobwtfA/jwUiOGXfkY7W0P"
    b"jeK4Udyo7G+FGSk4uCxwmfgEOUNgz2esJwy3wLQncyLdIh6By82BkL7ARvhljQD/w3PUL/Gca+ChLyWi5XqBR/0ao26jU7KTHZi9f7P96d0i6piT"
    b"nc2CyGdZX3IeejLSOsC7d9zmVuhBdFfL1p2zqbo9ugSdXsf66UNnp4w5PXtQN6JfYMrnpbAY1KDjqAPh/cFRGd0BlwzWpQcgMH+wlq/feLcgsK8T"
    b"45E0DPk+tnj4gN3kCE1kbj+skZ/V49v4x+ho+PBF+KjvDNl9JdeErQr7AmZPUbSHfDBlpDS6A7h98ZCCm7S79Rl0vu4hn2mJZzcqKrT/kJCSEsL5"
    b"+mogoK/i1xOK26BBL9wlCIkfGnRIoAslfATPdqeh6wYdHDgthgezgM9ohSYl3hEFzX7oHVxxyTsBZUA2f6gEafJj0E/WAUgL8ltZiV5+F5FqTNX9"
    b"8M5OJ4Ei3IiKFHr8ll4dylGiPodixJXSkvCXWu4jBJOgaa7VeA1zbi8Q4l189CvJo7kQDQrz593aoxvxG50MY2SQbVe8rYsnwpAA5VdPdgQhdLkS"
    b"P2Itk15C5qucbFe98SXDVGsbbWLoP7gfhwOGSH/yh0ShTG94zlv+g23HjfcmVpexhMoOkLTWrUY8HkFtEWn8QcDNVLTz1Uizw3fFsVXXjgoyIyz5"
    b"6o75No7ySeu3gTCXvFo1bB5UrDLXZq6xKkaT9MZVEA+TubOeNloGnZlBja60+Oo6Q8MAUPh536rT7lAG/GaFn8JcWc2TDSEJ+fb4ruhcm4muyf+A"
    b"tkxwh2wTssKZAHptZvI4Rr/JT4qGMlVtBDZRNQL8TC1IyHbIZ8TWSqu654a+XNU9KlxU1xjOx1qzS64Xw5iczCreBxF4DfFePZkHuAG1ZzRb52IT"
    b"ocmAbUmsPzQFcoUd0ICJE7JCpTAml2JOu9lZSf+kjjvZUz+Nlj5d5VGJhWRjJfCCGZ1wG+i12xkC0ehCAdvOHWRAFaxAqbbHRsl3WEhHCdsAI5ro"
    b"bFGpiEcf7QPf4B7p6J+uyU6QREG2e08FlRlvPFJbJncgdVajkx2qNlnnNNPvKcejL2XR6/LLopN1NXqDW41e59TRjxAZSMk57IEmvpAyc1xhTtRJ"
    b"HNCYxEGyltjZ60AG0PbbpRRfjeRx/x60OxeD8r1/hxKdaiiRrm+lR5DKQrYy0F+PXAvYpLCkEknSFvd8oIyqtzn0uVocC2rFnLgq7970s2uO1xuu"
    b"r3+Eh0TsHvILy5CJBJehB6cTJNNgcbZSPMmh7m+DUmXePegAuy30DO1GditMh5WR/IUSMYyQhPRw6e3U5AOvESzQ04Lo0s9fYBhTb86UJzjDyyRg"
    b"SspTU2LSznPQ3CdnmDT3VXRP7gKi+wzEoNW5R/BITBVSMk9JWiIAoi9sB4qBe4PrIPB1GwRepADLPY0Bulyf5R5tI8mpJIFbqL10vGJDKZ34OiSG"
    b"bID/1+sPgDClH6xLU84coM0rqgQUJpNFSO2+4tpC2A5aWbI/SNa/aCMB+/42pGL6zCouqE6rOrP9XLbMUry5VVidXR+ddqnslTaJp13XKw3EFG9v"
    b"oU2ksxPdeFSlVf9oIbKTlTD8mdiqz7Du3Qv7MKyd/w3GU+eAsfZsGN9hNwRx4HhxW5A1rx2cHLPq1ERQ9UTyXwM0wwNBRkxeNQEkl07ViAWtMXmt"
    b"s25f+B0g/1vwdjz9/cXpse4H4zdgIRGimiD7Ym0GUJH5SmQXHlhbNeEy1H6NbRMmhsabe9C79N9SYfSMDI1BEwt7G/vzPRXpOgCcqmrXIInTX7sN"
    b"N6i/Sr6AXfszOou26c9BXDIKL7+5jYunZyAtw+sjkOPMa0Kp001e3Cit6M8sJJsX6LZ9xvQUjSm5oTh7r8GlLO2QEv7wjDE9szjAHGPCGAQwCmfO"
    b"m3qRHcTKYkauNf1MOMmDxX0c0xvQJOFtDVmBkLHWhJjG8TP22BR2AmT+mnJySTctCCPR4sLiwWgtni1XAUpuaUnIrYAWqXpBo/2ODTYs+kmQ+Rx4"
    b"ldQhNdJlD2cHNcUBquw3yV0qal12XDSNCrsLmrHYEVlmc0j1Wwmx44VK9CdoR08CNVCB5sad0PXwF7UlUUGIsQedoQdqS34Er6G7akt+jM+5tSXr"
    b"8FlWW/ITfF5TW/JTfF5eW/IYPt21JS9b4JlXW/IKPNk7Yd+WKFbwvS3o3p28fEs9Pgq2rMXHBVtQck6ev6UWHwO3PIyPHLolKWnfgl/F0G7AOSze"
    b"X3j9yCfZZrrHkcUM1581kIIedCbPx65ChsXvlKsPx5uZYqPkRzWkBXc5EhYuMCOtIlOhnsEXNPAILkMXx/xsL3KDIfq/7gXRDD9YBYLZuAV44oXL"
    b"qTiwH0kbg57KKs2CqyrojS3N0Rsw+yhs6R45Kp+mV2/T0oY1eAElyEBYNmEVetuYzuJHgWJDRumlQ2HvQjuC7F2ZGf6S5Z7KUJ4cnXqpfPJdqDO6"
    b"DNSDWyxlrKl4n8waT34FP2VsB9tevO/kV5HuLOCAFj9rb5hN3knVB6tkaUoz8O0qa7xK1qzoIuBAvwXv6Zo38GdIlV/z6l33mO2H7k74AR3wGQ0J"
    b"V6MZBf6zoKioRhIWeDrQNlLmjdd8/J94CtDOyMQju/DEwKXI7M/XH4cqWugbYPq7IG6jiLiS677QpCOkQKNPZICffUxYhHP5R/bs49HKJMATegDX"
    b"pgAnSM6uN0JH8GARnTUbI5qXHiuRzSV0bGEA30LWd6B3TkcC706Q3xDofo6JS0fg6VCrEp0DffY2Lz5f2tgud/pnW0S0vtfi9blrB1mkjY3JAWif"
    b"LZA2tepTV5o1SJt0aVMm+0qJtPzvpbN6SsfGdYQd9cek+gegL6uWe0oEEM/RTyvy2+cAib5Fokp7Hos8d+DAV9PRHxp4soe9G2R7A9ImS1l0pgVm"
    b"b2AZ9AJIwJuRriGBqOKOTnozIE1tjU5zQ4TM4tLU7ePiYXsARrPt7H33ZjmfTjhG70PjbcguOS1JZ2SifSfOba7ktIdeJY/XjOR0ffw0tN5kKuwf"
    b"CltDW3Jaf3hbQ2/XO5EPDF7Jv1sRne3Ur+HvrBZ79ZwlnBtptWgUaJ6aL6bPTPY6KGK2bXlaaYeuL4wJkYlLdkBzmgPt8K/Dfwf8dwlhJzTvbWBM"
    b"ECniRtAByN1AHumKVrZB/qsIGnbMvPoS73xY9ZBuYV1A0VlZLPI7GutVD3UIIYnd+hlm1dHjWatwr3qoiyK/pMihFOkhT3bWwrehHsT9plvJwOTj"
    b"VD5SisMYVsk3zXCNeFQUVq10ogRbCALNvuapTpB8ZzuSNoXNdvBN1h+CxEH3awJT0DIN16goaqCHcGBKQlkoGXCTdnNubxe8M+YPDUr3k1Q2O5/O"
    b"CXUE+QZqULPAG/8KwFQ3bqDoRx7i24WQ1406bNYKaMDDvWfnYT47BZazz/CYfn9BroinFLPaz+iaeTaq+JgsbTweYF1B7Wl+GImdKqv/JDxAf/CH"
    b"6QUcuxVI6BUBWLgBQNjTka5RSyaQPy2wxma5UATq0CJfMti0TiFhcNOdpQq73kFXod9Kd9eApicmZmbQ7frDPGrU77EoGpDFr3wldxaEB+kHQdpI"
    b"5kI+aVM+3eOjZZLgI23aoX/7EDkyf8SaN38LGndkt6Uq8vWlUqAjOvntqvp4uG+xFn7ZdTWgUENVNn3gq/BTeG4u5F/7urIDAlucBgVKqvqhs29l"
    b"Bv8YW3U/JNEVq3A/pwqv89/cwVP81RjaUpVFIeXTHHoGO/izvCqXnrOq+bOivD89597Cn5Xt/Hnbu/x5h1ui56KL+bPa56RnaBp/Ljt8Hj2XH8Vn"
    b"HV1r5synV2TI5xv0iniCp7zkky2fAzZJ9ZPQ5OU9KK3GO6xgiK5enC1tahoXT7yAYe+7UmQ93XrkPSCtfgreNv8wgwos7gfZ5HGxRB1PBggrMflU"
    b"n+R4gt+ZBHBWV2JydVbv5MbEFJ58SFotY3JHn+SmxEXUCKh6NL08SbO0OBdSL8VpSuA5e1xa1AM0rFR553qulFajBxF+E4ji/2XGT5BWX8DjfRS/"
    b"x4z3S6uzeLxC8ZvM+KC0+vhpii+n+N+Y8bOk1Qd5fAXFP2LGz4VB5PGVEF+zGONuk1b/hcfdgXHzMW6RtPoJHleNcddhXEhaXc/jlmHcVRi3XFp9"
    b"H8bxK+qgz1Xj4lWRrqylQxI3QzwOB84sn7DGSJcRvtD8HggsgKj8prcxKv9micPbKD2CNwZ7G5daI/HDURlE7X14vOppWr2SvPlDA4vkBaOyJahl"
    b"Ric9VyXXx0N3wvpVNEmOTnLIUqDFz7qqgHHkV5XmhQbqP6pKL/b9N5O7TfE+EEnlkyflV/Groq/j6vCzVvl1XDSB6II9MMvvSau3pbCsCNooj9uZ"
    b"eInutN+Ur0Z9uBAb8G6cAH55g2pM/gkgE2FPHgUA70uRewkR3pdWPwgvDRwZD+AQ7Bi3K4GfHGvoyDBx5ma0GCrZiE+U3kqSSUNVlplemk6vgVFZ"
    b"QnFjeuJ2puLyeuFezUZg4IUUfSqFbjW/Z0gUMO7TFKrV/Ag3dSluXw+a4cl5iFcofksPms3j8eUU//seNJvC4ysofm0Pml3G4wHNDtQsMdHsfB53"
    b"B8b9wESzDB5XjXHTTTQ7cZrilmHc1Saa4X2dgDppNGskNBuGg7Y96UwjWj+as12RbiN8JbxGuuUae6T7liX9ZO+OmpEwrQ8sHYLlYeVWeTmtIZSL"
    b"xNuS1kibEWSZsnfP4hKcb5k1y9JLLdFBDhCsve0g/ko/jQe8x/3shPTzWL9WxIf4EUukDXhgZr/jidfpszYv0J2JkHYaL+pC9vM63UejZVbVHwq5"
    b"qkrzQ079xII0bl4F8rOvs9kRHqyg+4x2EapW1qDmLo4lfkrfQsEzsCBNGZDLFsoiIy/bnRwBQTF0s6/uq1BmwNuxZFbSDm1bUk7XsrHm0f+WmwOF"
    b"otwSuASl7fpWdFXcbSQLkenXHwuhLSqUgfKRli2zWPLiPuF48nwEbJVPfkBCQu+0ZnRt6+BnfOlDLylzG9llgbzT3VEwf87E5Bv5XSIrl/bsVz3o"
    b"Ix+X/NTeTFpRnr5cFJKCvsBOFw2AUOmXNon+cbHwEGXc9irInadEGi083pYHCaGj0HA5ro88eQB+gNCjEMTsK55Ho1dcYXvxdsBHUZ2TO2NiKK+4"
    b"rao0W6rrJl2s0ZI8HjkysgEv6lLGxZWTB8uGthW3BUe3qnsT10VtCqhbof5QAMQfyKx428Mn1HHtyt5TKjoLbaE5HlS+LfH5vm3Hwtnbvn0nju6g"
    b"kNed/Pe2rqVU1Y96quoSly+hZuRSM0JLKP6ryBGJ6Mn/cRPCXqxemt1WJd0br5LClirpnZjZAidQIig1kFfB68vgAV6edodxrGb+CcdqHwwXjdXO"
    b"1FiNVaK2Geg5622V6n4nokGFOvQzkXcI2/LvBN7j2WsMUQHCPhwKjj6g7k2WefeXSZPeLW6DrlT8h67sl+oDeCFoNKdcZY3qOFDpDh9WrI24nR30"
    b"bg8N33b887at8XA4iw8yDG44S43E3ZAY/hiAlyezq+TSrBBGWoLeVtx335tI0vWQovRoc59OQSOhLVLdTiHdqbjQu1N/x3I9s/L/t1PhEHSG+jSu"
    b"CWYJ+tRh9inpoimTpbBozhk23Im9+ZR60x97I9VdhSZos0fHEmNJsE61P+Tks3pmxXxiv1N32fLGd+kuQ17srbuAyqJoNzbgsrfimkf1BTQZVEFW"
    b"fQmK4n9TXhZ/YRhnKS/zKPI7lRf4Mw+iiuERyoIZExTr3tqraddTKo5t5vue0/Lx1rBifhxoZ3CBPAH9d61xwGGg2L7U7QqxfNUa4xcrlOcEvftq"
    b"spnisG4PevfW9KeLFWKpixWavuO+HfQfnfhCGB0Z9+i3GfSlw1HKuA9xtwxiVnP3b+icz4MEqD1yWOy5QSVl3+N/VVXSyDo6Qf/fwqTSoKtbPu4Y"
    b"O9WWOLpQ0c1ulPNM/w1ul7V/u4RuEf5gO7TJ2xga3evErEbH/byKsyYDfh1LMjfn0rEMc6+7ZRb3fcneTKxIn4Vfabnxj6JgCV1snmxctYJONmaa"
    b"5zn4HuMWPCEoRxWLfqQcRGI68DjucMrmhT4lP8HNzgk1eBAs+4/8c8VjoI0P/A2dBPSva/hpohb7+xCBlvwNYjJTR8UotdOOcFju7qehbLcRytFL"
    b"oEgk93UIG2mXij7+O3Z+44vH3Ks+QzeNTFyNRcN4a8s66ljmQ9CU3LshlnXpo2qQBGw3ijtxBG/n8FhH8laWex3k0KfxBk/fgvJHdFqtfvN9eJ/V"
    b"5U+nDq/jfTvt+miebYDCmlomL6MdCvYBwslluVbIW7xPF2r4DsFbXSDP7DFcDQ8hiOazlFzTzyB35x/4CFymr6AqX/sDgsFdy433YccPhQYpUfuo"
    b"v+Iu+wH029qh3483055x1VSPvw+6hUOJDjzV620N2fVpPHsB7oFZ6FpMXjfuREHmmcEFN+cH2UwH0Kbzsaeyn8mD6E6TWKjwumjOjmkLBuWp1n2K"
    b"990aBx0Daq3R8czBQLxDRI3atk9i/nwbbxHahL/SV36bxpWyBcqwMjxTIcrMJka6Tof7QTNUtp3f4cRxYcFM/PqqX7NZevmvyLhRdSBIHw19ajcO"
    b"tUNZMHkYLiKfd7nDtsKmwW/vFcn7RSWgpH7nGYWY32FLj1tqLM657xHZZQCAyP3oaL5PqnsB7Q4LVGcwOv7++xDmA47izqB1T6A4xt6WpY1Z5z6v"
    b"1RpgN38j708ioVqksklOP3P+h9wyk7/Zr1s7WLNqbVSsLTDfNfjh+CzZiH1nkRnf7D9qbA94m2r+CPMl+d9mjUkL20aHrOiE1RnHq/g+6Jz8Mu06"
    b"N3ms3NRn5xtvcPRdcSxwRaeqTXYUG2XsSAB3CoFaVoPse7q0dMXkAFvglL3fgCTCOnyviLL323BGkHXJG0Vf3bGQPVDXGT6fPguLuIo3V+O5v4cy"
    b"0exYmWzGvfVleBRFhbXrkJxWKU+QnNc5pTyFPgXGr7cBOXkZTxQxkU5cooN/n+1fkkf70oFC7Gkle1dF29ReFG1Vb7lj6VKldIZj6X0qfpuMbVfH"
    b"TXMo4xphdTx0qSw5LXhvu1v1znQsuY6+TECGVH5LO7S5wGhSSqc6ln6SvFRmByVnJs9eWu5YMqxXdk/qS3jGDqV0OmRnTaBwtBqmYTtE120Vzm8C"
    b"vAtGh19xL6oSe4Ns+3893cZag5olcsQa1y2yNskpa9MGpXxQIt3W8DSFWQDH8bsnGmSYlt90ZoTCBvzXk195AHoY8F26qo1O3dHnyfLk/NJJOaYE"
    b"tWBmjmptD0bt4XvQs2mGoweqaEIVzz5PJsLD+T/l7H1A7T9lG/ZfsuHBNCU6yYbZWbZKB9RUT9ICTWHxlF9bqqfkZC8718iw8mUgE7IHOl0Y1GSf"
    b"X1MV6Hwo0NPx5Xf/Tx0HvNdArLoB0PIGpy7R5Wu4l5720S+OAQpcDsCgWt6OYajQmJXjGvSvdSjRctG/Rs3HCuXOuBi66L/Moqz5hqlaOWa2hPoz"
    b"C4iONgprPjfE2f4XAB4sgBg60wahgr8WymvjZRA1Kg4QHCHfBGfYqS7IVml4fQ5VUwqb/KPa5FXdbqkeFVl1gUWFwggGMhTiPCiQH/Im8BtxUL5Q"
    b"/o5m0AFXnyKzmUDTrI1lJogU/PBcLCizcuU7C0+iw6DljmiOBVv2Hyvqm7ekyY9uC0F05CMp7YY+dLEwgGf4cDstyLp1+25cvDqd7qFt6f3ojyV1"
    b"o2+DrpwEtuYrjBiGVIcqClBK6Ucfoc4BMT8aBOTQu8ImRenbagtO6pt3AUotmO6YFrV1sAkins3S/9grLrJctOGX2X/SK05ZMFe06SsxxsqdmoBT"
    b"3+zH/Y1/YEv+AgxfrzwHkOBZQK7uASI3WPGrH7iR1aqvvgtfd+mXQXpyhJ89TZYUhfFvcgcZflEDuEsBw2/MLPd4EjnQaz3YaRimw7zcidwdhyFk"
    b"hyFY6elpXn8ujxT20PE5TXrZV4axTp+Kvzu/Y287obIuFbcdTujFMMh0ijNIUBW2C9j9A804LWZY74As3gMrRvtZE7/enr2jrz+JJ5p29GT6MUQk"
    b"nT3hV0/i9Xm0F55yi+175rQPVlQrrDtQbPhx0vwX8M9yBC/AOwQu4N8R1b1fYZPuoG80+PRLv0LZwefu+Vjw0nJFe9m87H2qwr+8xuYDu5hKh8Kg"
    b"e0vpI2DlyEpPgH6lJ75EElTt1g/TS0WB/g6+sHIYoJkF/IvDr+/AWvkn7oOlKytCw1r4t4vJLe5Zyq9UKxr/wKLcINC8/4O8ZvU1d3KHDTqVY95I"
    b"n1yGDjlU+k4oHan0ESpguyO820Logr+JuM/ThghlfroxGFXdIEvmsxk2lpXMDUanQ3BKPrvJxvobrvk1eCkdfn4D74dAbPIp6RvwocsoKJSobKd+"
    b"MXQnUG+ErzBvL7g4siLfFvawKT0nUM5T2PQCfdcuUuOyeUuuhZC+5QscpWVu/a9f4HnyOwqQoxcqIJPiV0JbbCKX4ZEyV/fGR/KHuaHP5hP/jGp1"
    b"A96j9nPzWGId2QID5ClId4ceQeJRjT+VSFAU/WAbNsCPu6v/wEms/wqpRDC6hL4aswy/5BA6Tx/4BS6cZael+ofxa+bsmsjnluRI/ZsTPDo0SD8O"
    b"r2zZMj0BzxYfqR76+yeI1CiRZgei0Sp+EYy2nn8jFW96r6PvupTe4AhdqywAfmQdzEki8LINVYbRw8GkjX1ZWApDTWDJzAvW84hoKoHOLc4CdaZX"
    b"TDnGVKTvkSFJHEjnNqAp0Ucpl/4QrvCeMnUmXTG/kArhdSZ9KQniTQtoHw96l3sqpIcvE/kBphL6EB19NIy+hELLVHIuBmmFf39BKkDzuLQy9TVv"
    b"KrJDj0ABNtkZHNfFi6VPXvrZnmCUZ5bZ2/yrD8/QNEGqP3Kbx4fuNFXSvc1V0uIDjippRQwCuyFw0AaBtvo2vxRoxen20UlJUiGnguiVkZLT1AVt"
    b"irV/isC+pXuqYEjHk0CsMCcA+iAn0m0JZwM0EFttzqSjSsZXa6NZcjOW1KNVXMS8Q/95C9CtoTBKfnJV/f/YexfwKKpsYbSfoRMSKkAaAsjQStBo"
    b"AANB7NiA3dBNqqFbooLiC6PBiK8xQjfg8ErsRNLZlDIjjo6PGc4ZPeLoKM44EBA1TSAP0JCASgB56kjF5hFRQwKSumutXd3phKCee/7vu9+99+T7"
    b"OlW1az9X7b32Wmuvh4d8kajI2YlKFM14uiNvaYni4/daCB/j0iTb2qxP5PrhCKv3I6Jeiuwbi5I3nyZkHMtfdq4JXBEUCANR4NdODHrkvPw1Hl7o"
    b"cgw5CP/szrK8IufleSXwK4PfKvitht8aeXgLYULyEGKVzS0RvEj4jyNFHrCoExcCPliRHsGSgHlz5uHNYpazOMgPTlmOVV2P+LW3n8Lxn1aR5T9P"
    b"q8jyb6djkeUqmn2yVB3dz0VP9oOzfYNqeMBjwniLTkfwpQfjQ2gimyROk5fnxiBLQETL+sNs3FaITvZKKKowWsK6uW4I10PDiQ3/MsNLoyh1wGmO"
    b"UuWk03TShoMJivQ92ziGbSEM+xuO1x6sxf5AX34evWoeQ/Q6V0WvnQ0johVxa9+zHdHq17+MVhfWxqJVGaaenH8KFx+g1TtPEX5Nl28+RX0/wvsu"
    b"Tz4VRVOIXYu3reMHCZG5Neckzi2RbUXxq3IEY9WySuC1RdaAHkqVY1G/1mVNmoif6cfotmc/0981anrwM70IYSUZx1HBTj/TqpyAxQPadgQsGvL0"
    b"48iO99/nQOtGRwUCwH8ZMOQWR0YlQgI40Mnp7mxHuj+uRk9u9yF3FuX2j3QwN+SrhSW8yOIOPJmp8Q+SHScRABT8miRqvFSMBnqsnKPNy0Lyg+Qs"
    b"GB2lygYoHFy8uItlTpQmUh0ideXav/WwZgrWhB51XGOVrNbsscIz6PRHDlThN2hwM1emJz8v0R3YZvDoj8mPdibDdpjoZOMSXKWty2eK+dXocIDC"
    b"AMg5Veid5h5YlG3ufEOaqG+TTVQO0Dy6w8j3GiDzatR+0teSXhT0v49DqcdWoLoVH4b1jo1apdrm1wirnlC4+/JcR3lNF+PeGI1u2RnuIt/rQgNm"
    b"nQR0k3318tysVrloK9KyMwyivpqTt0PkxzqTOHV799ZOEhlmhCiZ97+EvvdqaEJfjnESqlNs1y79x9ielSDXa8PHm/NNmqgPeXs537DIdjkirECs"
    b"haeZnGJC5EQ2FvkJgJOaZGs4uhJo+tnvqrqkrq0l64AXuYxvcZh3GIQSQs35TxjkP4QQRdV69PVCCSqklbb6BDF/kUF+MoQzPDEubAQcw7633pEs"
    b"lODZVWuvIl9Cq0uTLJS+xfP3lb2YF+rPzwEQtYTR8ER+gNJqxXwXpNWKtu9807PvNUBmSw+ZrdgLyIkmiB49wHQqbKeVwgYT0A8pmowdaIhQWbrb"
    b"f7K0jvSts9frSlwan7G1l8mX5miN0+Kt1jcIbg14a/D1cZTE+QwlvXxGcs7LqtQYxd0/R4y78p/Re0TwtXGLjew7TGp8ivwnTPKtlQi+So++Wig5"
    b"EQXf4yb5hkoCXzoHX5jAt5OohkWG1jgAIXQ1mXO2pScBKgmYH7aK/BwgpmSESli+gtJq3flTOQibfTOy7zVB5oMfR0BoioLwR0jzQs5fC8Kp2JP1"
    b"OgRT79Y4k2+UGKgxYFUdDgSlEYEK8OyF8IwjePa6FDx7VK+8yE45yvJ60asJp2qbsxRH9mKDT/DmLzbIcR+j6URKr3AcrHsnUwjvLNKSzgSM+vhH"
    b"6oyaguDAru6yW58EuKK7wewlJr8p2yZIOfhgW5oA2QA4KEps1Rf5xiK4fSOBxH7vRW4pZ1HMcXPUcCPX4ufEIGhXanncQVYbvrdVb/INcTNvOilt"
    b"9Y1kMVGWPuEbadpNc7NZ6dRPrt/fyqcBfIgU3NPSNqM51PIUE18sYvYkoeQ/eehCt3SbSX4N10IwrvkZQvzLU32CO39Oqnz1RzR59Dh5drHDqEM6"
    b"zp29LF0oWRNphZFIZE4KVoOdlO+gZdVAvoTq5bc2wZ5gwzK+h9AgbG7pAYBg44eRCZUagSAK6nMc5XFphtamIXVn9ykhclFoYTWRU6lc/LCzSfzZ"
    b"yVxXyT/+G7brFvwXxn/f4L+j/0Ze+8C/Y3ntX/H9TfT9TXLchz18/991fv8tke9v6vr9b6fvn+iPz15iECQ3PRmWxrMpieoEmGKInQHv/jE6Awx3"
    b"qzMgM/J5r+qcAXlQ7n8+BS6v+Pkp8B8f9zgFrtzy358Ct30cOwXWbexpCtR/8H9uCpz5Cr75Sfwn47+v8N+hr3AKNH3FKfwefRW4WTvGwjjgyE5d"
    b"BqM7E+7lzi+ETzpWrjsPBKus9U1AK4AHRel2GBfQics/QiTbkn1vqi9RTsIB5N8LvW/igQS9JCjDEfcDRiycGS2WE1vsi83RYp0FPieesUfHBrIZ"
    b"h/AL/Z9tUAeA3rhwAKYLPQ7gww9jeuLZfMkB3PxjlwE8HVvM3NMAUn5mADOPqd/gEjRBLpof4lKs5aSBHD4K3+/YMe56FQmQTVdrNEWbr4R/gcV2"
    b"jd+qerDIzBb8yYEVqYK/j1i8Ig9JWt9l2QN9qUw/Ag0qJ14BKfMTWqekaYXSZ2GErTnAzpJKS2CJQSOUoHYbMB9I72iE0sd4DovvnuyB/us9wCao"
    b"Eo134QsE2hRh1SMo25wCS/t+cpBXS/6Fv4BpLq/9VlGaR+KCF/y/cbIZVkegHQrcgPls06EErWs2Iz1cT6uCZHE5/4BCZ6k3iRr/5EivL8depwSW"
    b"WDS+PvKSCoT2dIuoD/ktseMSnkLDMDYlLSTr1mmFknfhicPF/1uAiX7+vOIVFsy48F5kMAOLTRrfLHk2VsdmAI/UIObfbPLod/vswgYekdfD6hkn"
    b"/uC7UvhhtEbicTp5RES2i7t72krxJhXzTYDwwpOQTOQyjXridqE0i0g9PucM765yHuC5zKnGqpQ/0KlsQ3ftfJg55HQUZ85gOpDvkRaKRInY50bR"
    b"VC2niuT3DsPMWXcEx8jlbFmtjgqcPI5NOHuyC+3+jGIbTZ7hzmw9zJ4lMHsEsXgJnz19nNm9ffGtvSxCKQZwALwL82UwftZFQGwdJmLrdpNHmjhz"
    b"JtLds2LOSbJV+Xt2rJAJMfqbWPx9LrFCO3us1SKUvIeCjOze/nwPc1kI0rvkW46h9LaW5toa3qrvKmzxF5qa/9OeU05bvSDdq1Uj5HzuYTXykBMw"
    b"v67BKQhDdTrZdHVWZqvj+BUDcNpqBYlCsbPp6eE3SI78OYZhUXDu1tNXd5m4o2a2V371a0XJBurLDzC0CyVox8jB7X8MIK2f/2DxEj4n54hsSmZ2"
    b"oQmm5PZ/4eeaftGUbKLKP1UFZ15Wg1OShLirSOanTsmd0Sm5FKfkBzMjU7KBl1enZI1aD1TAp+RONRY0n5J4KNFmUKekR+Jox83uAhz7CNS+IFN1"
    b"BQfsW+lBmJT2WbGiU+nRtCaYkek8ksLipyIu3YCn/pCvjGMe9vd1NIw2D5eV7hODs4o8qEX0iSf42Itu1ljtTMuDNr+TDx/HadBC0+Au6JQtBxDI"
    b"LYYILIXSOsIZqQah9GPCAVF5hrDyHdIEW5IJc+2vyBu/fBCPIhZbANu9iT7iGT6z2Rb5KbqZjtZdeVoPW5yOMsN58vT3FUX9ZL/BJvypMdUv6s2r"
    b"LtmOVdl51VaNb4I87iDuEIutcsZB5KfJ22Qgz6qRr2qhgINmPBbp/R15Vi+ZC6WbbXouBQVQTIXV7UJvABWRAf5LFxngW7puA3xJh4rQijN7RaLw"
    b"NCqDsVIuBJ1VQeyp5G0iRARf1MWq5SHvouczbxPXMVSFm98LK7y1NleLEFhGiPyBhgK3sLwO7XoXi8wFeB3WR26yAzYsKbHIzRyw5A3lDiHZAHSO"
    b"R5Mc9K7HaoS+rrUOW7XwLFLrBSKkqI7ihGfxFEzU32TiTULl28Wgd7U7dNLiQneJZ0gSW4NiCKi0GCpqY87i5KDLJG/4B18OdLydf3MiBfQAllt+"
    b"NfICElliMvR1bmnd8gly6T+4tKzQA0tKzI+HnQKA0Ab0F0C1TJ7fgqIA/whg2+eKAajIoNRCfXNLK1dscyg1LtsF3/0i865ufhS2lvJSdSPwMJqk"
    b"O0U2qwhWyOxymCVlKPRmrhdJisihrrpSX0uLDN6VcQGn5GrjAkNaV69R2CQALRrtKductgdahKee78AJ80AR69W56XFtb/iyFtj4nnqPRB208V3O"
    b"ciLbXFPEm2m9/OXfaDpRmLJohtIkrVpFX/nG94gMBe4UamkI61Ux5ZqTvJxES91b5lHP7T6RB78FIJA4CGpVEOwpA9yGrhxh7xFxjdgRDyHugRLc"
    b"nzaN8h0oG54YWJGoWXh90YcvcpLiVU1kfiJM0eU14jEnlv3MSYGb0UkEFr8VgCSf2qeuKCDZmDcZRdi9k0h0nd5VdH1PFYoqd8oTMeKL5F0rrw9T"
    b"vIt/zScP/Wvl1/4KSEq+aQ/+f3EfiYYt8rP7+EyZJwbFdHkMvdzYxGMkdsVnb6ctVihEQBlHaa8vi6A0mGX/auFOQT3sdWJAEJXNRI2XekBinuAD"
    b"awGHES7zMlledABop+WihrX5Bsp99kUOgTAEOVsu8kOgs03RQ6ATTfwQ6OumqEwJT5VX3W4g5sUEH8zY5FEU39Xu/NtgA7vtlzQVkHOwtQnSgBj0"
    b"uS2KPjd3R59vdqJPDLkt390URZ/zEed5mlT0OaWpC/qcly73fffXYM5nsJa4pk7MeW6vijm/29sVc578thNzNoY55hyLmDNexZyLPYg5JW8L7Gny"
    b"8IOR1oXSoij2XNgdez6Ar5a1aISn7fiqVENHTrNaVNS5jqapD0+MauQ1bxPqXHcR6iyzuSqFgIK417UakdsuT3BZEW5rgCJzUgkTAkors9UIz47D"
    b"BgArwjd4Np28vNyUDA2WqX23oPPB6dB3IILUU5a5UNGjSDihlruQ7LJCH0SorvYMPMw+A3ey0NfbJEt/vwSi9P29E1E62YRkYNqX3yDP+TvCeUom"
    b"HhuTCDMfSI2j0IVaPK9adYKw5BiOIR3KLii0YieeLszFXsojoYuIu7B/TtvctEeF0vtgboZnlpe2qaQvgzXgZdsRWyJ10Ykw16oIE2GtIswyjjAl"
    b"Vy0Gcuehxgnu8gcUJmNZkZcsC80n3NAu158SIw5Bu/sD9QZzTI5OB6O/lO+yX8qHGALyWZQQlnBLdoODJbup8O1pgPjm2byVwlN9MT5Wa5zddzPR"
    b"ZPXyv9fxOYpigfAEnGQLxxd92MYR4QuayGyjGTYXEeF2jgj3UsBxtpOP/1kMNPLNZxE8iFtTIeJBvYnwYFnPePC6dwgPlsnrvuFxfx4jPFgmv/Jn"
    b"RHJT6/H/6s9UPLjyM35SLo+m9Pf3qPJ4zp+in8muOoN5aBJTSdRbO5JyEurxNXvRi+pe3Da+eg2n1iqV4mzBYy0iWTG2HGnPNCC39+RprjeAOxi7"
    b"w8Sy5b/8jZRVEr2433L9BdjtylepJ4Of485D5CGKhgE6drSGRY/GuJPw2APy9a9zNnktN8/P66o6SLxTROenmy5k8QkcUnE2YBMgcWA4R7jfRqGk"
    b"vw59C+1BIvRtigLpBG6KE7db6EQPvk2yxncXer365wzSH5azILuYPTvZ5yqeRG4mJxZPIreT1yEtbqUP/ynqkcCH3ybyL/+Fk8ahUmtyytu4BoXS"
    b"NdQScBVEKMOrPNxVhafRpR4vgaqXRNoTkVeDx5y44cqjX0eMxR+6Yy0gkGwcxkJgLI3Jl7ZYJftWpREeJLQQIf2qeyD9ZgLpt4Z4XU7+8eMRB+I5"
    b"DPcQQwICtnubPuI9JjFQdYJ3JPIaaxallHJRvx/lEL4xnvx8g/x7WD9u/TbfEFfp10j/rCPG3wAzAvewIoC4/260x0KD+Fa93T8jBrAiW5OGezHA"
    b"Fjak2RjeAq65WsI8qItAx+aoosMRD/fvSp6RCfRasvvidTuUapzMGhJdqPoGTx1RA+HQkW/xtspuRlNyYcP/cA3p/+vXrKEfT3RfQ3e9QWso+X+y"
    b"hh587WfX0EW8Xi2sHSsnjFb5IoRRemQltQOq5+HCvwVaiepk39HOhOtwsVDyO1xe+gZcXq+vJ3WGD0nPgBbVnbio5nj4ojq0S11UTnVRTVAX1Tia"
    b"q+SW14mU1+dOridCAphM3KXU7eTRdXxNYQxBbqzuRRZY/gFQYGAZfNmnE3U4M+biqppFjn6xHC0q72r5968RCbD6IhKgyOZaJwTWEwlQ5pGSnFMU"
    b"BRcTshZ5HpUUsEdJgSJaI2giHF0e+wlEM5AYKFJ7th6JgUmf48dwYfw5jKRXIb8Xk8Du4WmvQlogrPUJmCg/izng0f9dYFmDxpcuT0WkmD+rAUgC"
    b"3+DS3bCaxlGKtyF2Nc1odX1i97u7g7KnBeQqQhDZo7t2ZAFFt20DLSAYNsDCOhkJudwYyjRepUzju+r6kuJq6q/LdtkvZEMVWK4SnGtiCY6gmIYW"
    b"0koI9VJRV8vmXSc8NY9WsTcdN9R/cJ0Ya/cNVX79E5Rv3OpCp7j7HYGv2jBASavG4GGNvv4O9JeTn2s42+TRN4r5tZ7hje78qmksJRk9FDLRhI4L"
    b"W51aveDrLWyAa+BIi0df68na4WZ1dzVP1Ki+Qr3MYUU9ddYo/z4SauZib60X2x+JtqRBT2g1/mQxFEouOBtSFL+2SgzVJTfvnoKH2Kru8wE8Skgk"
    b"P3ZeIOuGlA2SJ1/d6aTm6ctUJzWWu6pgdJ6M0JRyg8lRpnUroZJK39di4Fut/wQ6t9kHJU1XR/zVbOusXzLfsUJLDlikxJfht2PzWgGWtfVGMp/p"
    b"qxjvh9dKVeC8dv4esgxKiFgGkX60ahszdALkCg8VJWNvzL5TraxWMd8qwnPSUEgtPeA/HPUYi+gaYGxMKaTQYR/C+03DoObvxbdQcmrq2T9tSZ3/"
    b"WlEaeng5opXeCJtkES1y4ng76CGZ/DJJxrkryArH3xTjoxa/F0zrV+vQ3BD4r9V15LLy93CRZ+vUYKGdvp7wM4rKiMkONSw391ujjNiUo4Vvf6lr"
    b"V1snB2uBFnOgBbYfWhxfp+FuVczj4G4T6pvLh7S8ZfT6un/32NxJa59ysmqybVPM2+0Y+VV9yBO1PcYy6aZ7kevgztzOQMs/1mKDzdD0V7U02K/h"
    b"sqkvtltAOy4ZTN0LTR+7Pff+Yf/xFW7AawmX78T9iYsQajoVKGam2YFK5kL1GIk64/pZFASPiyotblalmI3Y/7EUwFDGNcNqMaAbF6p7SIKQjkR3"
    b"p3qGRTG/maPVXOzqJjc25hzw7FLSmFrOs0vmq3BQ/UkKYuwP93K5aog2EAY2tmnm8LiD3xJDqph9N0KHyDRrwJTuftWiekpQ+YkaqHIQr/LLGgLd"
    b"PriQLxg66oSaKxvH7R9Y+SGeHNWEzimqpRfMBAEaqRih06ir5Of8VzqBipCuq5+AhXehDQ+PPTaDrelouVGnWe1hQ797VKvxZu1xsJ2Boze69+zw"
    b"2PZyfXUvunVys63kuNdr28bVSZgfNsZXWu1YGm3S+oi2w0IpCqSaVxLZ8n5rYQkarrlZvaNCY0IDvJumdobRXU8meT4XWgre7ndJs9dDRlLNNt9Y"
    b"DRD4h4Mww0ieNKGaBPXyKzx1APllo5Dl51zRaLLwJWtglLIN9pOVJdQ1MbDd4LadEEq9Cm44QxMfRfeLVZvQx33gyI0Zteh/Mev89JVbCA7RU9Oe"
    b"nUtSSNnrymLrh87E8zjjTi308HO6r3byg+pnPMz40iNazWY7d+cIgM1oLN+BxNmeHe6shukrOfjDwa74h/Bl36U94EvDT6SoBPjyiuUcX/YhfIlh"
    b"S5O7YMzY+tjQH5apePODJV3x5pApiDc/X9Ydb+aHONVtLF+CmDOxFuabMpl8G3e++23nu3ynNmLvr5jrp9D4xaCxZBnF8otuVWJgROEy8pFdFeuP"
    b"/HWU8pjOK0rQuP9hsh0lr/BmuYJjLX9kfOHmrl7Kuc3ofz0csRn9BNZHIOn5h7vYjHbFlYoZx8GSnoBMWa2sCQsOlV8+h1s9ORZMEKF9UXB2hOez"
    b"pOkPa8lMVH7qHEk8jCLrCN+5uRY6TGfAcp/haKOZ9nA0YnNy1m551jnyODg+BXpcjwc9Tl66H0s69xAZhWZRe7vCB/Aca7Qetwq5F2TH6fMCgU9B"
    b"R/sXeamSx29DziFiK/r2Q3zkQ+T97ZG46j4TDsC3OPwYS1r1kNr9qnaaOPkxPZ95Bfb84Yei6wd7/nI79Xxpf/SkByhHLm+P9NzOe/4kNbQzTMEG"
    b"fDrqubd/jMNv+bkqbuvZHe4rHQj39nmxcB/e3jPc98xTO57Q3jPc/3g59v7teV3gfrCNev9RvwjcP2mL9P6pedT7D9pi4L6B3BzIz/bjcB82Obrx"
    b"xYI8Amv7PA7ra+TftkVhPZQlpfOa76PEnfIYHdc3zu7XGda9OyxY0vcPUpBxdoZ/vcvaomDgX+9J/Hr1D6pAMNIwfHNjx2+h8T/Ydfxn+fhh5w1f"
    b"T+M/Gx3/g3z8Z2PHr+Hjh+ziQ4ewblF/WFVIqOrJsJ38ig6OxuCYqjrtv6lvZKhdfM1TKLYgbd5QbKRsm4jZn13N6dJ2wAO+gYBFrI9yu+TeaF3r"
    b"N8pbMFvwL7zcAW7g7JvQdRe1R/2qB71NwGE0oedzj+S1bOYHki65gmKSuizAaarv0SP6EfKIbqBXDUHXZ9D8EyirD7qOBG9GTGR7i4QpkB/Iu6R7"
    b"Cijod1NwNbo84OnkcU6aNpmepFnpBcGyLRr+Em63koDYm0pvA2vXkqH8APL7523wYBRdadZnmEF2kGAI/a0Tz8zHg8JOGcYk8/6a3/6bRtN1JHLM"
    b"CI4EXV+ja1fbVvThVytXC9gPKMzchfKmzofZ8tudD3nyXzof5sl/6HwQ5dLOh1x5cefDYvmR6ANFxZLv6nyuROQ9XaAhWtQhptMQ/4ufGB3x4AGX"
    b"NOtrSvyO07j2qLytJ//AS9tJP6YXuSotRoi3KBrWWy5q5wrDmbE++3ooP4GXBzaZJaMXG9YPw5vMucAdvN/QrZZL9+OHtph+BMvUqfybmEgT/WAK"
    b"jZ/LZ3Cc7Oyj0WALTW2/rp9reP0Ckq7x8kc/8f691Na9f133c/LMIM9GZHcA1y8xUf5EeQ4moxrdP7U8y82QpbwqhiSI8YMMNMbEk36c34k2HFSC"
    b"fHYSfpk0G2duis9rYJbN30cd4YQBUkA96SQVn+Ah0sQyxbzfhmRLa4Ez25d2v1DykmozPY+09VaR9nKqKBUaPtZYEN0cyrYKHivgoh3QuG3i3U8C"
    b"vTBj4iy4wAaY52CnxIBN8eXA/w4fae1NaI0zoZ+83or5Whs5qrhGZNuBfL6cxvKpGGqPA8rOzYAskVIq0bdu0NmYXh5X5my0isp2Uamm4QVOa/1/"
    b"Rc2F1VxzQY3jxUN8dcbzuqRedisMUsyvByCuQ5kWC6Ez71BbnChdVieyCbCBOA+nkyM/NPhJKPIcthY1o+ZftfOwtZjVl7b6BgSatb6EQLt20w94"
    b"NpK46Ue8GDehoaRi/tMNWK0MUAXYt2sXjoIVrphtN9CYLcIGIK8ePZweaNP5e2Hl9vCYQJvePxLvTeERlCTWQB+4xYXxpcWcJu3tZoa4GntqB8U+"
    b"Q2fJgQ69UDpGiUy5S6lYR+ktxVyQTR6w9y7CqBv38Yfdi7Q9RJBZH4n1s6iVDhq2LaLAGeSF1WrgMduLJm5CXWG/BxDuSFxJwaTnMZtkPJRHUR56"
    b"5VMLZYvo3RNwkX9CWy8pyb8InRlV/kO76QKav/0Zaqw2PgKJ2pjYJ6nkyjEmBieMzKjPUwWRdBB/Rn4OCZkDrA1n6UwU/kkj1s9Fe5nv3Wyb9IgW"
    b"pmkJbndO/Y/wUTMdgQ7j/HCxIl/QaIQSNHMQNgLr7M2mEColqM5Q0QzvbG3+K8XgVIMY/LMFag3OSS0IzrlMlJYnChurNqGP4ILv32repxqyWZD9"
    b"1lp5HeQ4WbopNWu3owLV1uWGIAZ0TrPogssj9QmlpFQqedKutN6ddqVvpPUOsgp3aIUNfW0Ni1Iytkq/00op6UWe61MN+gtixuf+H8RASGcd5Idd"
    b"aOrgTR3oasxkEvXbxYxP/T+ymwzFza8BQveNDjQbfJZAc5Kvn+1TdI1SFb4C4LYE9ZMHwc3DeAO41XgH3gCCNIqbcN9+GvsV1rFw8Lem5v7wVbKH"
    b"7oWVKZRiS+gInx+hxoyrrQyZo2ovjALj/F4NX9vxkYG2jgl2d+i4wavf5WaNDusg3yTrnVpftlPYoBM2TNY6bZWL0lxSrtZRfA5rWjDQUa536rc7"
    b"TM6xqU6MaUx5Fh5Bl0nWwf6t7kDI5NEf9GT86H8HgAg9LD5Ng706cNrgGxI4neRLsl3wwziHPlfBxzkU42vjOIc+UcHHOTSvAh2BLU2LfAS3Hmb2"
    b"bYn0NYWNvURphY78N9+iQ5CexLM+v0FD4oB6+S2Ku4BaBVaUKt59AucxDxkNv0fESAhNDLgatTFh+2B/IEfDW9YBfzOi1IeKmOc7/P1qjAt9POq7"
    b"YhbHA49nDpy/4E+pMd4bTX7zOqC6m8IDA+d/Qq/EzrT0GqNDfctmJ0ZdAEP1qmenqFVKN/9IGGgjlKp+tckrybZUWgIzeSssxbH34Oq8lWLiBp9D"
    b"uEjT4mBywzK+Fl6xc56MymlSooCBKRypjjKnKVMsVrCqpYDjjImo0p/RBDkSRGVrefEgeFFW0nssEtPF57CzS7/qZvvU1c050JvMWAxLtpSc/KIr"
    b"tE2ryUoO+PM/4c4dnrsJKSnZ8h3tuX/hnoOxSttvfJMoLDzf1/W4rw+ATs25m0cOyuRucx4k/69xYnBlWcTKB6gS6hWv+VgLD1/RXyWfYy2H5GUb"
    b"qFl1PylMjsTom3U77CjSOtTdgI20EI8Xys8gfdDoBpKuP8UVkn+4gOhZWosHCG0eThE5bHYDeTfqQCel6XhKEp8e9a0vAGGwwciX3EGi00vXajmu"
    b"sG82kOhtq8hd9DqlaUuFZM1/O3KqWOjWhzByqltfBykt7oCs9W9Qa0LzTawNXbSg+w22k0Il/p9oh8TNl2iH7bq8P7KtehQE7FJYi63GP1j29yNG"
    b"RfW/+BdUpqlprkHDuJJW4Dg2jOiED/cozWqQvtPXYCCx2HSYFO47I26UUMmGW/FFMgVfLOt8YmU4EUuTTtyn1fhnipKahaKKetLSIGGdmmCloK9E"
    b"55PrGFrrkJ6GgksZ1xL009cX6qUSQIsGk+7Po/ATe/To+hHpGJw5XANzAadf7lXjFXMV+FmopUTkc/GJol50GKfMVvfA0kKa2e3MbShub6YtLUfd"
    b"knIVc+EYviGhagrKozxphR/ggizTKpWiErJVzf+x3Jl2G+a+rdqZVmgJW5yIeoUNteHetp0LEqudiYUWJeSw1S5sQVRcriup9H/Jcgw47EI6GnJy"
    b"vVQe50EqLSSxAj9tfPM6mMRoco1QK4RSKBFkL1goi3rAVEjLGGsgZem467sVcVRoiCvvUqq0EBVMuhT8dDwxj4WejBqPJOF7T8YuUXoe+yNKOYNa"
    b"0cl6kSnZUe7RHA/3bdXp8NECj9rjYd3YOpgjEXeJABs8Yvs0fCNiyRmDCGROafJfHJIdfaMvMhXFJ0uTLeFkh/pkkSYfwbhjZcWYVdmKsN0zH0hQ"
    b"iT4P7Bajv8Hd4pU0/H48lugSC/em15W/sFMY1ibgL8adIKSj7+Sj0FUemXKKLOnK32pJrm5B+v9xpA7vcVDoGxerdUi5y3GJ4ULF9YoLFVcaLlRc"
    b"sLhQccHiQsUFiwsVF6wjT9TvwDVLK1UPe24zLNZymC3hq6JbvrEY/h3pE/WIOgJ9HFDL2GzX/hoHqasEA/UtfUyrKjJDj+dgjz3/ZzqJmCs8FDuI"
    b"wJfnApMr39jZwRItjzFG/erLtwkdbhNDIqmSMfM26Fu2lkfStBEe0BP7qRZ7iu8a2i7DQ7ZWkN/8VrWDjca1heGNV22SQ8gcJt0wD4ntt0dTWJAB"
    b"ivmG0eRXb3gfsildk4QHdV3OATp9tOPeiIFG5nXGK8FYI/95993b/rzmsGKuuVKrKUE5dqAqWbQd8h+Afz6baDvsGwtJbWJgSZvGN1gtiQ5cbXdM"
    b"8v/Xn16g+HVXoogKCCQJRgm4dvfYyrBuvbbH8yO1O/vV7qQBZNp6qNIaqdJ22P9lF+5TjQXUJTgL4MDr9ZFQG8RrqG4MN41S3RgaY90YDjRoKh3A"
    b"UsmDKdOWkcSPULJ6EJc9Wj1f4/QF357fTks+T6izxUioc9utEdR5BDUt8RiM7UNRnlH+0A9sOZFrhY4KUrMZuJyTSt5kR0UD6mvFLddQ4OBC9bjc"
    b"C+BzJZNPA8X80Cjkaf5lUhEwrOV6GKhivmMUZ+DG4/ittJHPRiU6uwf4KVwSaF2E3l7Ipz1ViksbIToei7JSE/Y9WMpr5k+BSlMQD76Cpdx1g5rH"
    b"VQRbhk8xPzYSNxnWppj7YxXoNUcx2wmw/uRSxZ8YOK9QEMJaH9EnCAxEVKVHOaJCaAGiiloEqHtS0qcPaTU9nSnClGl24CT1pM3DEFnAmP2nehKW"
    b"A8RKhZ7f22DCXHP7OHHYFnJRkyfys0ILHSF+6kRZ7vfDtT2YuGaiBGNm2jxgKqdBF+T36HwwFT7o9zcD1LOa6IzGvWenF6g4obMVN3A/z5N3DtVZ"
    b"EA/tTFZJQfRseBE9OiZLoSAirX6bYn7mGi3FYrBbl2Aw3OASU/WUZC1GY1hiQuVsCsiwr5k8rWeifXBQr5h/n8FHYCVfkTE+h7qtb5QinxPZd9Y7"
    b"k/2pivmKaxAviMF7TRj1QTFPg2qwpTsBRRkO9bguu7mMXTnvUi5jv7k91mWshDYIhJZd3G2KfE0H9xSLfmJdlWpAka5+Yqe/2oOf2PGUmBYxX0PX"
    b"O3ye/P1BYvnf4Zd3+WU9XFS/hbjccVJovNL0ZC+gINzZ3dKtqag36pamm+SArjOuFpcFdHOVAMwVmkdcvjRtsWOD1lkGq4E1Br7V+a7Cf7fgv6H4"
    b"D4hOvW9K4FuDr0/g2zhffOCcVihFT9OBZp1Q8j7dGISS1XQTL5T8iW7ihBI8DQ20a31PZinNyK3LX+MuzmX2Q2EniWH/FkTZP/W4EQOZPfQ8agEd"
    b"JdPp+OzZBl9vjNQk2kIYTxkr6Sf/sVd0ozoAdG/4TVFabHKNbaXRANsuTfQVaJGdlSbm4w2gm4kP4w0wqxPdBSiwO4kUZoJD8uplzddEM1yPKRg6"
    b"r+mmSJjXrBZxT70Y6NByG1YyZo1DhZgtyfHIkPZedJ1D+OuXC671ssdNqDCW6Q48aIIXJv8tsh+qZfbkIPeLYJEf+BpV1pNRJIgZxkBLT6/BoR4x"
    b"uPXAZycVrYkOnM8zW8g3VAzkYWjqyuRwGApMvAlnRK9wHO8BjYH7pr39Kzzq7tASg4Sub7CN4XILJHeGeWK5yah/UO1hxqphWo1DaQinxsR42kkr"
    b"z7wOXim7cXTv0+je8QYfN2F1r8v/8RWPjhAUk8MvYOsm6Sa9fOCYovBexAdVhzkXyX/bgTh74RgB2rjI2xlHd+fcSBxdIAv+cIw7S4nle5M2zUXc"
    b"yYwOL0Vb/dtcWu9ZDRRMcAfaMz9fie8v96pO0c0r50Y/YAPP4se4YTDSJ2bO/qZXWRP5UAN6c8SHv4G97z1tM3Asmot9SucRgsAw8hPz514KR2y9"
    b"NRZHlB6gIG99iW8NjxWlWZXyYg2d4VM8PQubkrI6JPdep0Wmeac8MxOVN+RR15JE+2DWL6GTn17sAZ0cf1FFJ+R2OmIhmRfjG7SbHznYcL5l7hQW"
    b"StOvnqDzz2gNVfqmMVvGElMgPxkGvACKZJUqy8djF9+7luvmkhUM9LVxLIr5fAktgekpyejsth8fkw7GZGwJ5KdcuERAtTJPFPXaAw9QAN/0wAMW"
    b"OjHhx1kUzDeZHwXh6QkF9m3DU5QKU/QASEZNiqJlyRrmsgguV/qlz1bayXo/Qc6n+JXsVpNKiQKteTcMfzULheSkNK1vBgIC4GAEOPgThM1He883"
    b"KLqwFVXWiqyoTEblmCNldaMM+YehkhTQvDsvkN2vj5TaFBKWTUkNmGAKC/J5zcUxdalvGFcX5xZ1rwV6V3yYVsVQnIRivnE/XDzSOCphddsOCSVB"
    b"lbTme/AAJAiuYGJn982x3e9D3TcpOhT6hzeL7Dbo/U0YvBKZT1L1tnMqLOiJeCvDaFiqPZbKrKdjZjuSY5lRH1GvYpyfN2FoJw51Wl6TOuwcLruj"
    b"qHfKiLrLkZ7k9xOHazXd/Wf1fL7AjEeRwT/wsZ5Wi78XcbBho61G8NSI+bUUUiho3AKZZKZyy8YN+BRCB3fZQ/8G9/5rebaJz6O0m+2S74vkXIU5"
    b"X+A5izAnhe7zY5hR6bprcxHk1yXDxS3dlAnUJ1c+WUn2UMbcPHxtfO8urPNzMXQuzhMcBxNie+DIjaKUWOlmhgYgy2rTUdAsog+kuJo4OoVQtrsD"
    b"1bP58QteT2v9f754ccQeO/DzLvkhIL7l1VaKXM6Sdt1Lp1a95bHZRIx/zJ/1CGTF7Lao0RcD51P9jZB9LbyW3zqD+8GI5+7VRk/lY5ymi3msGA9x"
    b"Q7IpjTRTurwTmcPC7KaQPCziK/YAig3kvRQPHAg6ot9G7IfZvzQtU8sjqKt6NHj28f0hch3vjwcmsWoGkWOBSktnrPY9Me/fiLxPo/fR2OPvxuQJ"
    b"RPOwncFUGWMxAAsoHaLoqPfP4GyCQZRES3CQ2g/0L5v07Dqkxhudkt1kS/BlKJVufUOgbdT8M5LjZKCt76K4CnQVX1UccqKK6QCiW/o4hKmVVQ7m"
    b"DBliddf2V0+2aoPTxsl/hazBKSOrp2Rqu+pqelC8iFH0fH2Q95l8RDz7vdtWOX+KW3i3iSs6lh4QBWdT2Cz3sdKOkE66BMWk6nAZfLicO3AHq6I5"
    b"rJjfHMYH1hhOkl+H6VSjSeSy9MjpZpcYiLHa9FxTAKg8D/pR2of730D5frTHke7BaN1vfIeemDDeNToM8wRvEBltX0c8wWUtdG75KreYFQtqXOI1"
    b"sE3XOsuWTZPvJaWE3vhZJiDS5sFC6wxqdGyoZtkRkR0WbctkoeQgTabe8hUoI6agnvfI/lPN1Vxd4Qj6ku8fx0v64ykD04ef6lLFS2oVh093qSJA"
    b"ycuOuAOfwPL0y26218NaxeCsXE/GWZHVuEMderdSLdo6fFd4mAbNMJWQyzrBhOFVtyILKOobRVu1/xiW4Xwy6tqtKoloufjHwh7+ENnjHMZq+mIv"
    b"7oj24pD/tIP9gPjFhf7qqpvRUnSalNjiYWfFoHc2OsGEUh4xAxgnl+hlcW7Y+91KzZSiCbCdtIqsER7cGZ952S5RPwvtD+T+NxDamwM7P3Bv3tk3"
    b"BYHB1R/H80qPrdX/QVadO3iPRv7sVNdObTsV0yns0T8hAVEMP+clRwkx1goXiRLQP+DP4WVAhq0O1qwKMUrr/GlO6/x0X5LIpiXLOdCWs2xBuie4"
    b"IBl+qfCzNPdBsZ91jH+WJ3t+qt8Vkz1Vzb4J5V7yTcnIeE9JRuuws01DKjHARKKwZitMvzWhsumwF92ainqT3E3slOQCZzAz/KojUKeQYSwwpaRZ"
    b"zz51SDcnyC8m4EF7CxcVCZeRqGg9ItFH4B/ThJfB9p8q2s4sdDitC6hD05PllSd5hwCJj5c/EnroD6zXL7p2yJ+FncFuwNaJvVDVcqkX/bAXL9IK"
    b"Itf+GFd+iuXi0J4xkXd/Bvb2n4P9zhM9wB5trwqc2WP8My8C/stqfq5M1djn1wG/UQW+swxgj/C24sjxJhOGTh8iazf7lNs4vBYf+QaDFDMbTN9g"
    b"JLBn8nH0C61pLqHK+Gewx3wGjdo1PC609vl1X8EW+QrUKXUyZLJP8aOgB1hkuFLio1/j0e5fI1bllZwMYNDPOT3EN4/xgC1STITvMCRACxnvHIUN"
    b"3m6dcLX/7GaOQ6pF/bfi2QbRJi+0SJN7X6xt3enxucorLdZ69BfQevcDrsqIQd8HeVk9N3pC/aaO6xApCKWfI8ef0QEoJouQ3adetk0+qr7ktkQL"
    b"k53AA3uyF5q44bqYPcmf4WB7JdEg30U6jmIwTn6e5K5xuK1MFoNTTbQvB6cmh+/xZIwXMdor/q1ADOqxtSz6jcj6TJdGAhvwuZfVyC/HceXUAYA4"
    b"plNNOz/GPUmeBA/hEYgB0SNVEMhNKVGGazJkvIIyQlJwkEe73IR6rZDCapox3BkGaSYjPRUdjQp39Z2BgsjKCySItJNCmtF2Y0QQmalDresjuDY+"
    b"0OKWifo1tkbfFeW6kddOGLUoQRQ+qhSFv1bNT0bEmHADlm9Ame0hZ7nOUdR2g/83opSjFW0NPrOXfUJ9wJxt0GDzX1FCXyRfi2uwqG3UokS3Wtt6"
    b"7Xy9o7xazNiLU84OOwpexdYm7qUaxaB4N9s75CRe8zzDv0WxxLys3WTfL38bRHg40xZvwoOnbDHRP9Bp9ZfxoLSFKtPnZHVhq/zXelJmHHzxe+6P"
    b"KWy++I2L1dPhGrrLQmmqfMU5btSfi7tuaSVHnrhe3YKrHuCftVsxjx7AdWJRD/maWFCc/Ak9cjqt0H8MtosOX2+RiXgIkCcZX5rJnTEuTYT5guPz"
    b"YwCl1XCtgB8QFv5a+DU4y/xN8vdlZKX1YnTUA6Dv63zI6a6OGfR4+R1yYe0fdNFrdcwpF72IDpkHcEqU3zqHAid/JQZYRG83gmtHUfZo/7ByhxbI"
    b"V8E6q8l3A274K4+jF6sJo/1G6806nwwD92LckL1y63k0vpOhGz6rqwmNAerlO49jpUi0S7OOkNa7xkyaX7gGlQ406TKkudlMQB8ZDcAk6AHN+QaK"
    b"GV+ISBhISSg6c0lTTfKg0XQ2q5jXp2g1XUB79hvcu8MZRcuaNLzRf39Dq0wxo4ZNEeApTSTvTnjjwN5KuA5QBq3dietkG66TGHOt7vFxbDsWGID1"
    b"qQI0aNshvFCpyghizkzz+MH8WjpANO60Rdbbai0J/tHoq8LI3QIUKea3Ukg4nqKY/5RCGP+GH3AQzRTWEqiNeSRFT0cNY2hG5LiZfGPnYcJsPEDV"
    b"yJ8/zRdFpoPmhxMniBnGa9egHBw4U/VTh7PlZ3byRWEFBpVP/fSuE2QAL9flFYbQQvYXlwSePxTJGTyAH2BmCQeGAKys40L8tbrup409ylHsWScd"
    b"7LvO3XmI3fpwus9gL3sYNqmHId/DsJU/bGmuQqWn7Kv948Tsh1P9IzpzybuAR9tEgcJNLGQvewTKPZJKQSJENjnZXpYe/gibpD0Xb3DPRatU2HLr"
    b"ebhe0r3Ob+BkT2p/+gCboFbZd4bIHg9ssLDfNi5MtFsfSfdJ2Eh4ZWTvpMpJug91Z+3GYxRuIWqRm7Tq3ul745L7pnp09wlrdGwykGY14I2uscZV"
    b"mb0dw6+3A9nrYC1cr+frEvWDCxv22EuW6gb5U2H3S6ZvJjKTsNFwc2m1H91/cu+dPWjtxPj74z3pSdblxtA9+9HAtnS3b2gsY7ZAkGd818lVhR3o"
    b"ejBBXjEOod8W1mUpovDuQTSZZXvk1ykVeSPfANF2fkFfjJMmJQLwqoADuipfExPgqqvQC2O+vX1Io7HVLprhc1ZkbaPbYb5sFgrI1/jGjtJBii8D"
    b"ffFdif8uD7Tpw4NZaNR1mN5/VH4/uIij+sEG5zPiAawOBqGMMPSDbx0a9Xeo2XcKyzXjv6/x32H8tx//fY7/GkZdNwwy1WHZ6sAxUzjEzyal4lQd"
    b"bMBsH7xwsybqpEP449YsBfrn8C3u7OpjvKsFvKv3YqV34r9Z2FUx0tUc3lU7dTU8MtK5TMwZOzz4dxn+G4j/+vHO9YY++OKEzWd6hXVI+TjTRFfJ"
    b"bg+5+GaVHsFVA79dvl4If13Q6uGBIao85HAexdaAwO4FqGzoi+KmS9LTivlzAW0xVCYPJeVVtNjCBdmZKGqvBSKxsiDb50ImTXrUheZUuoJsv8b/"
    b"FU4pq5gRxmsmJouNF6ALTiA5fZzk9OHZo/wX9FtERHBvQty9ocXwHxGX30METFvEuifhKGw+X1K1TuQhiKSuUklqlSySb+4gZJeAe/G+I1AgAUo2"
    b"kP+6s1T9232isdUuRdJ+UkAx9wIn0LcfBq+tFUo+V7UoM+W7inFbmwlIhhQ2HMW/S0QM7L9G2OhJy3NIU4qgwILZwoaQRzK+82eMM+m067Q+o7Ch"
    b"LjxC2NAYXihsnJmWV+Cw7VlwlbBhK2Rb2ZktWdiww82eQr8BwoYUU9gtbNgddroDm9GuWIPbcDlZyuPhcI2TnEhoEFPncWTOWStYgGvHoK4htIOC"
    b"dLwpBIwgqhghU8UIwkbg7rfNjpXbGANkKr9fzNb5BjDSlCs1Tp+o1fhNpLuOPtEj8pRoGaGHMgN5GQv5CLmojGQcwstMY4bKLuUOT6ByTUk9tiUZ"
    b"/zq953Jv8HLr93Rtj5DhSuPn0/mRYPRM0PBzZ4K9NF3OBDlejgrKM/nhzLlaCksx9BbskHTdc6TlfDdumcac6Tz03iAxO8vXR3V6uTAyoipT+Asm"
    b"yF/UKhdF+lJpC8LENPmEjfthOvlEUjrBiYXnbeuAxBA21gHOF4dXhUdnKThh7RQ5owA9MRAdK83QOllI/nIsSc56CRth7wg38E2pi90SCrwC7UcW"
    b"TYA9mYvduMztpTQqOQL7vv8xkrkNElnSHhfJ3JAKtiZygdtn4SR5XPhigVunTgcd1e+Te92hKOgC0p+k+nVCBO3rHSP2lyc8o/qUyXpGDROwfyVK"
    b"XJpruJP3WNvYildVA+o3XiXD2HVwkR9RzZgF8vvE7WDP6rWayH0gUavptHvEaoKvqiZTGKeM17QQa7ocz6R2Yl2JkcLvxFQ0mSqKqedmrEfH65nI"
    b"65mE9ezTXFRPQUw9Oqqni/4LVHYZlCQD7f6vqtE0oVbllYhNMduD3n0rfSbFPBjqCscp5q29tZoebFa624AfeEW1Ad/xSsQGPJNBEwby94Jd3SPy"
    b"uns7WbVi/kDHq38k4WKj7578qsfYFKNJ8cQlGgxZW99pUuxmJYpG1GlWu23V3KMlmfu+QbbDIe7uiNsOn5VzVNvh3niuU4oh5cKPeNmWs9aXueHw"
    b"rojhsDkhaqS4XDHfGM+Nhkc5pSm93MjYmRMBbPIKYxfj4F2K+WB8tNxUN6pJTtwJrIl7ZQm1HTUORnGId+X71O9fYwI8sTS2lqgJ8PWmThPgKhNf"
    b"POvQZ/PKVVR1+PX/dnzYi/w5oL0s6b9hpB0nnV6hbVNI/gfw0UqDfCDIfW0zinHTjyvVyc8H1cCaly4/n5d/OZIzJn5oNH+3Wm/smvfi/HS6RlGP"
    b"XHgQHZKTgmqkEmhpTExP1QpPlUXjf17qXMzLbkZ7DfJ83OzGgI71gK8dbLAY+srg1sPMn2KQf7sFHaQZ0gpa+UnDkN1n9+sbSm81+Pp62C7ywkyq"
    b"O7fN/CWjF5VUiOiUPdCLdMpMSKmz2k+vRj2iqVqNfIfqDgnGbhyDfgUkCv9SCQMwhsjo3Tg4h4xYGODXGuMT8D/eoKmsMT7i4pr4NUa/ekdHu+Ij"
    b"lWj58hikMTx0DKZo4bHjRZRVaiM+IrBfmFm+rTNuqtphq9rh9+NUJTgdKcFBHS9BlfIgtb9W6FHxVN5fq9rfvry/D0+l/h5AU3ZGh6TGw9T3fzkj"
    b"fX/XGen7JufFfX8PS9YYtLou6SwpOJJUOA2WSKIWEt+PJELBVBxlWNOp04fbrmq3s08xu+OwRx+0qcrSsFJ3kX5cdhxfcWO76cflRvTjkLOL6sch"
    b"RUk+mQfHccQ3L8q/YUy3aGsHjPj6n9halkLm+BTGtF4x1xl5e9md7c3D9vI62yN9vMKu7f0Niik1AUW39D1qcU4XWmsfquu9QW0CEvkC85pTDVxH"
    b"Md6genqAXWWNMfYgOQY/ZDR6oU8Pnw0hkeMbKmzQ3mBI8N8jKiG3Uuu7paTSd5PIX/q/cn9QpP65Nysd/E8yJIxQBI1mYhv8W1RJ1qVQwUYxEDK5"
    b"A7JpoeCVEnXi2Qb38JC7tMq3K6uyShwC/aqlc1P0HpMKScJGbQH0o3+BTefvw8+Bt+pIy/bf8ErYmJARqrpUzA4RA9fU+XKyDgCmHXKuQ/n4K7S4"
    b"NQxzVMyCmz/Bys3Y2tgm5rd4WKtX3zqdrTmbtwFmtZBN+P/qJ43SciWsl+ZobYeX11x83BANdTE9v+TsvA24QhbvEyd+DZUvaBT1lQ5WUqN5BfbF"
    b"6k9aFAcw4cVHVCVEPdl7FLd0fZS7Pmq0MY+SA5BbHM1V88ZMVBDObUGSKJkirbegXsJimej23LbOpEoLwQo4uSCeYTRfrlP9AFE8gz+innSgTmlx"
    b"at2xvTNAgimme5FnudtzpIP8ObaH5kgPE9UeYpYE3sWkSBfVNLWPdWof5dejeKlHHZti7mBsHzb8JKzyY9iULeR7TGSByADuC1g1/rtFxlpUQ9sB"
    b"gWyNv698ajfiadZGNAzZajC5a45PYnKkXkk5sFL5/Zj0dXQfiIw+BxubDC9JH7a4uYP0vHl+5M8+Jn2OjF1yIU8jV27weB9/JDXxWfyexv8pgfCf"
    b"yLJ9yMG5xArMwtbRCNKcFlSgFrDH/bDHSfJgKtpH7ofXwAoZLZbYjDayxMUcRrmtEd9UAzqvsYiBk1r/eyLn7bsLVZrrG8nvOxS9DFpMf0pDBirJ"
    b"tPe1CKHiu9GeoLIKzzNWVHEbfsinUfP14ersPFdtJBevb0yEL9tTzL8e5E9llHU1LPUkeeAI7gJgemM0AnknrSsXUzCMCjx65dYwzHgINdhrUUdo"
    b"GGqHjeSU6aoPSOnH/PVErqiSTpOlib9kH3Czqj5ddeHkjOLOeCXqLDuHE3Qq9twhskGibT86jqgJjxeD2VjtqJ94TWHs8tvwEFiSrPEfhPH9M4Pz"
    b"dI345oYLihKuiWimRGlhWH+B9g6/WZ56CEpaNPJvDiFXFI90602ldYvH2pJeATZ1wTViPvl9snbaBctxopRS5wauttXZYNX6MPZ1Q3r4Mvn8QV7V"
    b"noORquRUAmVtlLTqMZaFmL8PWpxvG3oNtvgw90zzG2gRlXDY92LoFLQ4AXVxWludbdBijhhY2pau+G6Ux43TaFD6dRUAYkBGk6+3rck/pAcTZOQB"
    b"UxSU/RpaxYAHCmdVhgfIV3f2dBLvvBrT+uJQFj3r220WyYFCG405In3y3SVK6zRopmXb7vOI0mJgc2c0RFWPEtHpfWBGG8ymGX2KHkxqg701eH1N"
    b"DpAQCQnVOYkJ9rIxZI0UaDPO/x5WjChKOQ1Ql78CoJFVJ79VHyX1VG1qWkPRbwszZlp3wwnpPeoQqge2i7Z6VIYFnqL5POI5aMDW4T+FsyW3s+ru"
    b"/rKi34wEC+y74nY8lZt/tfz1AUX5IJ57V0vfRYHAOmUFAMFcfjhalaVIM3rJv61AvwCHmXHiDaoUwtaydDzsjqPGA8eRPeGwTxe+Ql6Nhy5Bw2Hk"
    b"dozS4sRwCjMmQoFApT1o1GNJpSoc4o4BrBV45hguF/MbYaZ+cx3O1K2BY6oFe+JunKmqZ5/487j3UL6Pfi7ffT9BPvusWB+W6PwRaNd7gOTyzxOD"
    b"ywqBriy/Ag9QtqMHSCf71kVicDy2lLwm+dBj0KsPUbuuVPHDEnEls8WJZ19dTRZJQLdvY7uG7AZqK13DFTcCx0zKVvnt5oiIsVeW0txAJ8+tor4V"
    b"I2mJthZxSJ04vFbV4YEPAChl0RjY9QTYfRYliBUt/JBXEANHWuQJYxDJQ2/wc8L6eKxG/8knsLz7y++civp8SajRHDyIk6AqGfO4gdDD48Gd8mgP"
    b"dZSEluS2Fb4UHYUD6olr5npNHibxmJyAXfY42KeKueIcKcfGZx3IIuTUV5SmtxRnYxOwC5zZiTr1Fg0d8ZnU8xvUPUW3hJ/KQ9ZjtwDCDCDMAMLS"
    b"A9FD9XuquskIAP5n3DidG/HgisKaPgK8L1NjryLFjBybh3ynVVAva7iB/Beqr1AeC6IkbZ0qjExnPEwqHZJcxQ8m5qliyFxVDIkK7oXcw8KCVDf7"
    b"iuImXzRPcmGeAJPhF2GeAE1vvN8SmScmMX9Znpt950KPu6jAVaosTxHRDWqd/OW1Go2tRlqsXapjbU7mX+wqbcWZo3eyQpg5HNK74AM5WH0PU+eJ"
    b"44jmPPlk9r+AzrlqRIzBJqKCPdK1w0NCyUR80TlPJkamkAhTqHaRHrWnA0dbkL+9gGeZGUdx+uRSyE+jDk1EaQqlogbDvBNkHNTTPBJKmshh79K0"
    b"dN7lzukDnZer8TB0N/bzPa3qIQ+mGmez0eR6JnoIJn0PvLc42GdyznpqDJcGj93jqMCuu0qP+G5mrkJSBMEIPS3Cs/f8XJ3wmaE6mH7z+GHY6Xex"
    b"XtRUE0ozkDwdRuxkvaivg3UFkKuNrLlvcDECjK671Hr7ZJS63hDllSpCCVJRNb0IYGb5hjCHVlsXaNUkU86/an6myz7eZTo0sL/LIeebA4N24one"
    b"TPWYDzIDaPG0MAo3+dS/YUEgMhkcHq1at6jD/kx94xsCm1BkgY6Wb66FHfMqIj0UXLszOtfu+Frc4MIJItvPzly8tAfWorYcrGQTruSb36aVDHsA"
    b"rAEGa0B6IDlmJXfKV+SaLai/UoIaQCzEqYQI2w94OnCuA+iywOdR0uRRIBRm28zacUAowMraAYj8x2thW0B7g60qIldJk1ogFEaRnTbAIheVoT0U"
    b"qkZCtWgev5lOjTGO9VAN4cXB0Ybke2E8nG6xXlL/nCXIZe2qTWo+EIFAb4WwD9CpPOwUbC1Syu5OQmm4XNpKciLFXPsD6v+i1YxinvAj6bx++Jmi"
    b"wA76x88ifQjsVJgg39Qe2VGj/nc47wS028OUl2xl3q2h/oYNzJG6msOxq+9iUhxdDHw/a/HktxPmPOPCZVNLbjx3+693VDusWqBSHMEnx2XthqdM"
    b"bVado8YxEhtwcaZf9RmdVEetNT+johkp6fHRRK552XF36Kc4T/AB2SONrJzGEo9OLnc2Z5e5KjpqJ2gXxTtY9dmGdVrfHya3OputFlSodcAuI03W"
    b"yT9cg9gB5v+yBnleIvFwg0Z3+iCZxgzHJluXylZBQhUFu3VJuh8l5/K4eeSO5SQZBk5JFbMr8NjJL0QKZAsln6ESJ0s8hvod05inOV0xL/+eVKxK"
    b"0Beu8JG3ApnRANk5aX3xgXatUIqhkm6S0oDeXlbpYR1u2w8L7ga0vM0hbOwlbKwtQGfEX47Egw9vRYEt5B/vCFTrnEH/toJAe4J/6CZUQJY/gAx0"
    b"hzlSHEo1ZlBq3IEandf204Le4fcUs+17tH+ANh6QmzcTfVDPfbej0MULLPxe8rV6RkjWsMWm5lc4f3thpJbGBENsti67hY/BNx77P5T6X6RWBVXQ"
    b"prFXfgbopXBF17Q/4pHua13T7geeL7yaAOWRvNuyKl3Qk8tVM0HoadAFU/i6H0irNV4xLzlD/WfLKExDJYZpaIAO3k32qHAbki2Q8W64RSeYQNX6"
    b"B6KOdc2UkTjNq6dYtcEp45rfBkaFeRvwSP5+4CObX4Fn+oStTtlq9xmLJg32DQvkj9OoZS9TyzYvwIKuzzJq1PjDi7v4NI7ays1Mw7g5ptti1f5g"
    b"Gbgw3ul3gY4O/yhaAI7AfeM0NPlx6sdzRy9kfhOr4zenChCRYLtuMazzBb0qItGPUYf0ErXw1dNdR3fbdkC4fyazrQ53SAH0lTQig1aSR0qD5WNo"
    b"h+EfAdzxJmybQ4ChcQTqMeazJgM/vqGNv/Wbu8ETwRQ2A+3jQjWimWnzoPRJUnxqgbvzP6B+UXXzlQr3bci2xWqYS/PeFItPUJStGtdZsnVA6TUz"
    b"vjIw4u98oBuQSND1sSf/DHEUrhWQ+IabVXvZKXfoAiz/xxAnZBzvUGgkE2AkJc2ZU3TQZ2cb4BDXcRc76tUfATzxF8V8/jTOn42o0z7rDYf1d+n+"
    b"RDfbId89V6EUN5uWytyJQe8H8HmD+uAUkyf7gY+FwLN6VBKsd4faoUHvaba3PK7M9Wxw2XOOLfyIbOjfvulQVCcQpUgzoH7l2WlS4oVJ8H66ftVO"
    b"7JLdmu3ro2xFrXIl5A50GJee9Ja2Cs+gzGU6KwljnsnCBk/bpKnCR68NsmfrNA5lm4Nty9gadL0rsll/ETO+8ORXemxbhWcXk2bVrmlSitrGGmqj"
    b"XFfmTFKgfhEastUvPe0trVw+GFac4tbXw6KSi5yo6DnrDej0j//ugPm2dzpbRU2L+h2Ty5a2T6KSXyyVARvtEiUXfBTXXlbjCPxkENZUKpVOdgTI"
    b"cA9u+7BkIcesvVD9c/ILKEDCaGIleRj0xfWuUivm14r675D10wgb4m4SPno7lQYlebUe5vqLJ6NazA+5bZXCs6QpFFz2LpCyh1lNoD3SVEtMU+9C"
    b"U4epqZHRpn5EBUL9jy72jYc9VtP8e2hphgrJKeWetomtIYPv8inlzrZJZa5e+NVMRUfPTymDN/zwBKrsFXY7hQ193Gwy0JqmgsnZE9zLxnikhVqP"
    b"zf8XIVBIAQ92qNkBK2EH8q9AYQC07ycFxtbwEGRc2BeQkd5PibyfheOC702O8/EYGtUTuMcSl0C0gYt94pFczwFl6N0ov/ElrRzcLYYQRJbSyF9A"
    b"vkeaJQDePu5mnyjm4af5lnIKuaQvMmZ9rL/VFLzV4Mz2vyA8dZQs255N8E8iyxTYPZ7trEiy/wA1PUu1HDzFa0G2JLDsBa3wFLoeVKaYlCkGdqtB"
    b"pPE/p1HnC4OJ7/2gGYM4wCa+PM2d0RqZOTC1Jpcbxk8uc7ZPgh0HxptfI9q2Lj2svdUQnoUzECg9WBHeGiixU51r5YaxagG0p8ivgXmw9IhTO8UQ"
    b"Hp4DH2hSdEUUwdcySJMBdRvCJsW86ASsYYpBz7wDUePupv/klmTJPGpEQ7eoEbHnsaloN1eRmwLbZdkVnIZmxtH9VWxTkmaHN5783RQqdCtqzROd"
    b"l/TTCK3GAUSWWy+78QjNEJoO5JaH+RrSEVH0CuaYPLbtCx5HDsYu2n5ckFYeB199QgLsWTmman2SqFSV6eEfBsm4MQXFNU3z93IUTXRjRhMpKpDX"
    b"Zu68QDHfeJLk8v3w1EybY7BVzQde4Mf5LyMMFoQBBr3I4eoq6jTCYep/cM1DHJ4aVFB1H9BFphQDg5LLIzC4pt8vwaAt7dfAQAg8RZNbhcMYYWOc"
    b"CLRKQaAtwZ8cyDHpOIUS7A3sm66AFD90CJRJKlB2xABFVKEiNp4nqOgPcF/XijntRI+gKUPQzP62B9BkrP050HSFDfm7qyhE+My1ROCT0DcKn7wI"
    b"fPYBfFzsOxU+TcM5fLz6Fi9rI92OCIjmchDpvbZq2FKEQL2G6yrlum0dC0YJG4Gpq9ERKZe4mYMnGV0gFgRN5AlRWpXWhjrzttD8+s5Ts1weHQJZ"
    b"i1wxI4R4ZRYq00BuDToqamwj5w5OVkvKsFm75WkY9UwGuLlR3diXFQH1GiqA6s+eNLsTtnF9I6AHZwbqOXxLgE7V+9LsAOBPYRvIqIF1CB1vHkf+"
    b"Fpvl6GpcRaBBcG/5Mwd3IQc3gPoRe6yLtqg+TyZ1gR/HfvwaMDgfoFIHvE2zDR14lVbj+62Yfx7A3/8qslVEOb9fF56FNrTcahWVb1qvpJftsp9j"
    b"XZ9BIQLSePBKtRRZOD54HPF3Um0k965NZJdZQX5T0to0SlX4ad6Tm6EnZM0KtFhUB0nVaXGkwIeHtlcDZ5HO+xEHt0NF5jbJS6HKluL8lI87yHwK"
    b"PjZREclR3R9VFp4kD66JMpqTgb4bbUt6EXDMgivF/DqgZ1dd3lUGnlgHk2mrsAE4zcARe7iffKA6yj5aNlNbxIcx4w6g1lZXqWYPxSdyDaR+7ekT"
    b"nb3JBtzOjpLxCR4Y+gej7N8sB6ujDF49jKIZw3iiKck33tKvfUfFwDmd8NTzqHsYfCVNxFqDb6fZ6fp+GrmkDG5Jy8SoYnBNx6v0O8UrvNvh0bcj"
    b"PwczsaDzvBX1TGrcGdvdZ1tFabZWDJw3CStfJl2XCwv906Vxo93soIiM0NlF1wjDNO7NhcFDc57f6H+OAkHvcrNtijnnMM5NUZhx2K2HnMrCfV5W"
    b"jXF+bId9sDkdjmmPPB8m9i8z9C9LEKVbtHQE9603owPaW7SG1IFF4Gaom0LZ0xTF5tFPMj1syyfo+qrZg6RpY9gtvHtomjQuI7Y7X7jZp9SdikPY"
    b"neXXUoigao/tlC8t2r5D2ADroEHM2CNsSCjTOcpMbqWSXDz9u7MuClHE63qU15XJB+S1nfaN8LJPvRm7hGFF6nigysS+jjJD35gRyV0qIx0PqGwY"
    b"rywrAp2zvnQPq4fKusCn5/rYQTdTClaLtu8XZrj1h0TboQXDu4weuGJqZPNBauRA+GphmB3ogUPwFRYN7THrs2pWkZ12Z3SIto6F3fPx7/sg5VvR"
    b"JNrOz7eS9sle32+A0fAAGC7RX9F2FjGR4ILMLc1T8avBJpS+2p1xSrSdWjisWzsc2MqXhOMOhEdANrft5EXd4dma1GyoOQU4MmMnzF+UduLkWZrh"
    b"sZ1cYPYEYdLAwqBJgyQ4zicAhBD4MwXuCTfr4QoJC8yAAWF+Bbd0yQqVCIEFlPVCc9NPPL50Ji1hdZExddExvgg9jC82xL3JqhMh+5/IgANXPqeB"
    b"LvZ948L11+Rh+72w/seI/N9uX4pcslVRItFrav+FpOgeEgc50Cq585QGmP/P0NXPLixvdJb1De/DQ0m6+0DM2EdnE1UouQq0K/6Uclh2OqDxSip9"
    b"79F3OhUeDWkiOxtJfgmTfXFk2v5vIBdFaSq6tK/GMxm9s6yfF2Wm8xXUmYMK+0wtmzlIcUm5uc1zFDT66yvvDEHH0QaiebKi+hVSx+thu0Xput77"
    b"OoCfPSaI7Jw74xwqE7KQcPsBtzRZ+V54HPbftj6LFrCSp09cDYhSX60cKRAW7NOG8/CiC9+BF334FrwYwtPxYgw78RIXnoiXXuHxeDGFr8VLfDgd"
    b"Lwnhy/HSOzwYL4nh/nhJCifipU/YiBdBuL3SQYFmCgRfqEDYW4nkeBaqOW9p8Jbu9se5pDvOhFNcWQfY1k0YycGdsQMmnUP4Q5WDhTK2OmwhYeUu"
    b"ZAJWPZ1+Dfa9XjkKNbdraQDN71PVC9p1NJDm19VHPQ2o+Y/qo4EGRgFI8NHIB7gE7+P4KB/H+158qPl4b+LjvR3v4/mgES7tCXzkN+J9bz78LLxP"
    b"5DC4Cu+TOCCG4H0fDg0B7wUCSVgv3F7nKj0glB7DiEPC47cnFwiPbwUAVXEA+a+DTYB8r6DBEUzL1Hub92gp4Iq/wWm9XcsZmtjX7xNEa1nInbGV"
    b"3AAF2pIXbXJm1DkC7cKiJyezVc/Mi4HeOW34AbzownPwoqdhnjOEc/FiDLvxEheejJdeYRteTOFxeIkPj8JLQvhKvPQOD8NLYjgVL0nhvnjpE0YQ"
    b"naNh7i4Qwjtwb4AlYEW8GcXHH1UWCL+FX576K6yMmSH+wVDGroUtpKTS/xk/b1dHStLbZDeektEj7J1XAOl0Nfwy4Xc9/CbBzwU/D/xuhd+d8LsP"
    b"fvPg9zj8FsJvGfxK4HcIfifh9xP8eqdrNYPhdyX8xsJvEvymwe82+N0Pv9/C73fwexp+f4Dfn+F3GSyn4fC7Bn5j4GeF343wmwo/L/xmwu8u+N0P"
    b"v4fgVwi/RfBbDr9SXIqBE7OBfEEprOp12p5V6QEeO9CGHv4WLKp2GoCCRaeRbZalLeW68DBhQ4MY+lYvbKgMHOklbPCkWIS3Qm4lVAZ3jnK03DsY"
    b"HgbwC/EjImFDXeBoL6Cy9HuOlcw0WPzDAKyucpOrpM6/j3sctiNW/fY5UtSYDVitMtwsb9xL8iy0VNKoEjeTqv0WMeRKkcd/GCWplqwnm7w8PM04"
    b"jqY/Z5AcIBsmSy5X7swUpVuVwJMmjS9NVGCRn1uUANtcq9M0yEAH5iKsfLYncFQrZjRChh5NmbbGeEOMyO4Hye9sifbj+3djlCQiPhIHDCS9a/Ti"
    b"99zBTl8QsX4HoZ4Eke2QDzcoSpg0UHrJz74D932BdjuycJQ8bUuMpnuMssnDP9L57WGUnv9tEt3DlpL01wGoL48+4VBdwnxQo/qo2Naj7kOuO5/H"
    b"zBJZs6u0Do8xEQHID9ypKLYqICCX6tDsFF2XYmQsYpHwpIoYJDqE5f5lP+UnUzHxrOQ713AthIvCWX1COmOorhS1B2DuVNGWtLg3sCVG+fc8/K8F"
    b"Un7LU1bwlHRImctTHouECLYl3clT7uIpVkjJ5SlungLcctJUnnI9TxEhZQJPGcFT5kHKNJ7Sn6cUQoqdp2h5ymJIGc9TTtPJGCvicUOu5on7eWIZ"
    b"T7yMJ27niWqEEYEnrn87qppEeh4FnXCIh1x3JFCucio63QQpM3jKYp6SDCkunlLAU2ZDyhKeMpOn5EHKEzxlcrQ1gntHZFHRRCDVnQ97cU049rl8"
    b"lPjn6Va4/QKVYvxGFMtNL5Rr6QVrIKmYvJk/YWhZadZ58iEOo7Sj1tmet2jEIt7X8PtcvP8A7yWWhxLcz+UneQUv8qdH1Mq1VPk9auU6eprBn1br"
    b"eFN23hSagMrzePXr8P5ufr8e73P5PYoVZedbXTSqAQ5zYn1/ShMaSYlsF/fWMeCtiLeOw+ito6d4M8qIP+3TaC4d35CFPJK5dVcHEFRtgrAyEe1o"
    b"YvilHLbqKQ300qvf4VCOVq32MB2bZnIKG6clOoUNt/TxBDVB0VTgDIqJzrLcPoBJdPAOMmyYlgDvCuCls0xMqBI2JhQETVWrWQKUnWzA93FBLGc3"
    b"wPu4qph6Y6rEYugKGQUgzjK7rrP9DZF8UDox0qraID1uoMcy/sToAV+p7atN0+MGfITaDbBlJojQSeTMMCf2F6BiWTQQaI+E7ycLj8/UtXwvrIiH"
    b"2xUztS1VN6Emr22HR5ha57bVCU+d7g9kGepppmoWJOGNBYP/YsS77R2P67b9x/LHH9UdwXQkQp7eROLUOnfg6DBgAC3ujDp3RqNXH4pmQN+nanXC"
    b"SiIFh2FFCfC7xQL/7rTDv/vztl9YEQ+/my3w7w47/LsvD9LLcbXD9Q9r+fWlSn79TzxigEwUhQauv1/Lr3+q5Nf/IF3S4hBpeRZvxYu7WOYX3q/A"
    b"YrT2kETo9dEjXrbPHQobc9grL9lpmux3KF/hSFclaCAb3K1YFa/eQZolmmaJptmjafZoWl40Tb173JNQhAme+CL+tJY/reVPlfyJLo9qj2zvWKHZ"
    b"3raoqmB1j/A6DvA6jvA6jvA6/mvgdVyF13EVXsdVeB3/vw+vuT3Ca9nxi+GFad3hhWnd4YVpXeC17HgsvPCpE174FAsv4Z02BNkvxUMlfFG98+fw"
    b"xer/xRe/Dl/sSu4JX/wp+f8f+KLhf/HFfwteP/y/F1/8sebn8IXlvf/FF78KXzzbm88SE86S+3uTTESH5R7VtUA6zjjh6T9G0YQAaCI5Fk1ghoVP"
    b"FsTCn1oWHr8lGf7daYF/92cWQA/gd3My/LvDAv/uy4T0aXbMlovZ8jBbIbxw2zFfLubLw3yFMK+JySjeWkS4SOYXanjBGpjT0KWjLXxOG3BO570X"
    b"mdM4DJiDOHSYg/xpNX9azZ/W8qe1/Gk9f1rPnyr5UyV/auBPDfzpCH+iy6NaBLCm6hfm6zfbfnZ/+9/5+ivp4fiY+bo1/v8D87Xh/6n5+nP+FCkY"
    b"oqyGqSjdLZQMJxlopVAymHwnjvX3I1a6P3nzC45pBkZb47I+ke6n0KAP3Ygs562pTnZLoqP4HHnruMojJf1eUG0lPKjPhYcx8u+ARQ3UKVC1GOKe"
    b"N7P/QXqPKaRR/BrX7ikI9mr+E932EZmuwJk9Tlx2nxPmnCPQrl2e4bA1L73SwaqhiIdVb8ajS+H5SgfbwT0Go6rn4E3kpqQ/qVbmi8DfNs8XnNaF"
    b"WjQUn5LK7KbwdNQ+C9QqNVNGXoNnpzaoUfXxQfVCfVArqV5LN5t4tWiaVVrp285V5+I9wev+3ker+Vl3ih48IECTUPL47YD155Vu0cG1v1e6Syc5"
    b"Pg60DXJKbos0+WOnkFMHT9I0i4OFhJwdGSF/b1dpnS+OTjq24Zns1D5aTdXP75eBE8meYEqaB3l+L1pwzkxL9WQ0eIXJex7wsMtGJNPZ6J4FAwoc"
    b"xcc0LV7pZU2Lojiq9Zjqb/EwKMtQXBLYlgxNZVVatRhafCtATqksmmDS+M9c5Ou1ewwJUtVlu9C5EvtWdu1AIUOb4u8bo/CHosPwbU7uKc2CboxR"
    b"w3jADlLP7KeYv6xFP+SoV5nwpqKEG7hPaDySR4doHsn4Tx1XVma7MOAk11lOrC2a22i90GPYiWgsN3JOR/HkPWlq2ASKKxZoMywajLbemy4oGs3/"
    b"xd53wEV1tP2epSgqCHZscVVUbLh2LJzDUnRRiCioWKIssMgqLOsWBGMBUQMSFRNNTCfGqNFESTFRYxRUFBMLpmpMQU10FZMsoAiicqc8c9hzLMn7"
    b"3u/e77u/+y6O//OfPs/MmTNn5jkzWXfJ9iDjz+F5VufE3DZwIhvsTZYs34oxb/TQIrYFw91wvL0TumGu0XkmcisVkm7qfTJh6N/U6ka3ea3o4j9e"
    b"gQlWCavwXDPeqeZ8ROeisDvnw7KLnCPyTuE9+pRwREWs7ZAr3TMQy+FZfPjA15ZkfP5GVh3ObdoYTfZ9RVoYGhyiEZ16H3ceybA4F7kX25prGk4n"
    b"qlsUJeY672tAdZfYsxQrzOzjfkLXLUqHFmFFGue7RIkm+w+F56oYvEbW/5ewXAErzeQdvU6ODs2rRRFUXEO26uOhWE80lN49Bg0UTZN3/l8onQZK"
    b"N/Sk7YoLVcSzeJOD23F1WImek3OtBu8OV7EDJwjpaUC9NQnXsmwfy8b9hXxt85uQldZuuJH5w9lWeJOhbU0cd21xJVvB/M2+B2F5Mx6x7wHZ7SDz"
    b"WeluB6Gdi9R3zoc4F4WsCpbveBCifPKOB4/Z8z87wOTyuA3/z1VzjoeCTC2y3SFqezanvFq86VNEEczqS3fuDxr1iJ37B456zM79DufmQYO/S3eX"
    b"tvbS5EbasaZ9d40tdGjR8SBUS0FE/X7o17ZXXqEa/ljPJvtMA2i7BNhuv0X2Ecyz2/76iZ7afRF/hFeKNzvcSyonwxX5r2hDpsHJ4bjzX8LdSLwv"
    b"+dr1NFYzOv7w9j5Qf6juNG6yfPo55AxnmeaXKjXbKjfTLyca1XSoQo67j8LS1DYXq6CX295/m3w38QPOwM0HKLu1+GrL2+RLvmOP7o+nTyPncFeF"
    b"5ZVWb53DZlYd9CW8Wmv6nwtzLvX0Cmll1+ABTLbNq6bY0+KNBjX4syZPL+Tm0krt2apZOBpc9kfdTGlY8fWmloWefRUV7RMTJeMbz75qL8++zUhs"
    b"nl7hrco1Wdczqb3Rs29YLHaIxA6BYQ0nkWUksgzElipsqUQ2KmSjxDaobbm3su7GMYZlly/39C2mKbtYOjmk10qBM41ziCK02pFPT4uzZyt8wODR"
    b"/8jjIXkERk2VHYR718axJUkV1s4oIGrg7eKb4M088RnRnUfi0dhJTd6R8LzLEZ6h6JH0tXrtAoXGM/RuSN59ZFOruYP61ZrwnpUR+EwozYkirAF/"
    b"PQKP10JHzWxiTUKjcnzwZ+jKk+kdsC6Wc2huS0TUnpuOhqG+HQ/41GuKfcrHFlld1YVOFU9hZh9bjplzhRdmtWPtnqv+wiudhS5qz0+LyHes/Uvz"
    b"vvvmsnrN+f7fqXueq+gbuibIRZ3XWr1mZhP12sAHY508n8Pb+geO/tlzxcc47Ojzntk7ydiuImzMXyF5pyM8g89WPEWzh1IpGpvpuQofMJF3JPuS"
    b"UFzeJO9cizK8h3r/Y2Fjik0/hI85be6Ck1f3u5Cozg1y8fz0KMYm6tzW151Rqdeu4HwbGgIaUO7SQrLuclwrzjwWBziBnvS45hH64DcKrObIcQpu"
    b"TPRKb1MnIhR1bvs7P4blfU2+njtti0QDlYoWRDHrS9sgvHkzWVwdesrWO42sMQUyNcRnZjmOL1z7VJKDErJrH1j9yAGnIWuDncmnFGs9KlaR75Lw"
    b"zj9KvKwU2NDO6zDukVwr7aCKDscXkANgZc8j2miyY89zYXm1qPnlVZFTRK+T77g89tjxljNhxfjTLDSMmt/QbtNhrMfYxDoXuW4g8dfdX9QE2R+i"
    b"u6Gq8EYxMavIaY2+nJoc5STLnQm8KtHw5SzeLyjXdbwdf9WJut/vGtpdLMKpkd2a6BdfkZLNOMnacZ5HO4e0Ox6S7lMhfu4djzsG9JbQtggGjC5D"
    b"L1bMRPI8UQs7f2U3KKzNAlfuw6tzVo8xdVZlTSauU4Wlg+2Xww0NdPyed9527jBW2DpqOYSiKzkM368VfEFGlzsb2i07hDON3LrjpMh4Mh6l8fB4"
    b"8njIOX8OH0WGv8D9yrbsTfo4cxIPzXDcq4ttaxgeX4xkqMbV742PaQjJnTAMHj546Et25191Mj02ZIzrH/XoRXE66gzRHX8JPbbx4Wd5RQ7fBB6h"
    b"3wQOw0q+seRrS1w36eQklBB2Oko6Gd/Qo7Txhje2EXi8NQCnjR5vOPmhJ3EGcHhfyAXeHhkrDdzZwL4ZjHnSN4PRxeI3g+G4reGza+C7QQ/fOxzR"
    b"V5601gV/OFgcVBOC3xqa2Trjh+T5ipYOhaffB/oVy78PzA7zJnquKI9qt1w1Pkq2CzK+z6nbSl54sHzRq7fFR5kdMBEfZem5Cu/wmujpex4ZrGz1"
    b"zbBEjeeyokTP+q5nVxAXW6Jn9MAXyfWggXkr8Omqq2iYsmrPq9WJntP/QC4lnqsHEduL7T5bgT9cm91LyCZhhp/IxmHwhyUopl4dV+KRfKmmp+tb"
    b"yF94T48dCMLOXQpzLkYpG0pRiF57cYgVv+LWWGwbkOhZ0c6ZxFXhUY/DrPVI2EiS+LJK7TnDvRhl5Rwyxcih/0ry0VzX4GyCHi0IzvgRmS+ROYJL"
    b"WeUZ07UNsY/xuEjyOqMc/JRit2vELgb7/wnhVyiegVHUn0cLin+ixK+jxL1cijVr2x3PI4m1PYL+69WR+riKQh5D5jtkUKqpFvz+hRqJ9PmKArRz"
    b"o+Jy9aLJlqEsomzM+RJH5k6LMdCHFN/XjiKuRH5O4hKja2wuI3MD2fUqo+EH2mgGmNvXcH0Dp5WcRfz8jtJDGfQaHp7FKv9iVxp+9lHkjhqC71Fk"
    b"TkEcqGAzziDzCxSqGJmjjoVCNTSZRD27XRhBrxu4JXyAehfcnFCZzN8NS/S8O/CrLDyJdPX29cr7DQ2J+dancCX1zsQdouvcFXj/QPwdosZBPh6+"
    b"1DUUuyZj134O7+tjXOuWc5ylA7ooxxdnNC1cm9JUDUWJ+Q559OwWgkcKRSWXzGXDjl2qW4au6rtWoEAld69Wl9RdHLgHX9cNGrh9OW6vatSaS879"
    b"9QeyQW37igK7XWx3Efupn90rPpP4HV6Rif2uo64ep0kMF7t+h/GSuVpRcunbkzit0pILF3t1yyJhev2Aw6z4EFp3yfWKdr1wbJUVHl0zSetevQHR"
    b"6tlfHis2o9aNLKbikNUzikvqvbrqsd96r4GDER67XPleVw1cDPx1ORFYObHtQbzNQOTc/tJjly/tP4Ui8AhfTgOvXI7DnNzV2IadcqENl1TEfIec"
    b"9rtGEr8xR0rqRBnmo7DtYqgIXGMxVsSUldTP+RLZ94qFjKXTlCtLqmNOojTPHbt8/b1eQ0kmr783cAJ2rZhxruTijMsIvybX38y4UXIx5veSi7Ov"
    b"YvGNIzHMPorsypE/j23LEL84o9dujFdmuG6j2HXdMpLDY8gg0cQcdcgpluph7Fwxu91nGM+Zvx5Wcv1iu06Y1PkeKTl3dyBPK//29UDU05L2YfVD"
    b"JfB4aSlpcWeRs+2uM/Yvu33F9od951Df72Lfp6S+81GznIGcLX3QReBSaJ/zltL2WYpCmXGol1CoChesd+gQFvXV3cmbOnT/+MUdjWt64Dly/D6J"
    b"R0uRqMaoElXeBXRJT/Y6UIRex3M1pVgXOZ/cQ60CUf/WSmND/8WcD88NLLP5NKXv8krbC/lkrg8fgoo/rkSxhJD9byJnPWKPTvIFefaVbnl1NcVu"
    b"lraBK2syPOkJJPEowuwrdyqmky2PAlfWWVppPA9cbWZubtMQp/qKsYE1JxSW9ti6udmTfuAxgLg9qFAiNydLJ+zWwtwGES9Lc6Jma2tOfNwnVm2x"
    b"u7vZYz8+Mspmb4Jd/iKDiKFFqy6S56HnxiLxnNG8Y+Rr+GmatUknNVk3y8l7ixHJxbXkJ3hpCP0rryo8r5KIbH9mN/wxOn5i21zwUUYRc+FkNfSa"
    b"DHLJi/bRICmiS9sl1GaQrXURkl5g9tLlTtZWeaGHs8uvIHfrnuxS59zQwyF5oXPpF1RkcpXuVh+aijdxIB8OkekzDVY8qliHz+KyDFvVYFGRDbMj"
    b"8o7TNPPOInwmNW/qPPKOQ1L3Rf/jI1pu442euqCB2LcKOrzWkJLYQl3FmsyL+AsPuT+ej1q47yc+5BvfrGNYFvibK/mJAmQM7oVf6tEg1rV3HT7j"
    b"QKPAE6pbcl189nFenDcepvUsRTJxQcMh9zGl1gFDT3oqyjTFl5Ua9K6BPxEls42ocV9Fg0KfJmObhHqGFKPofqjF+4O4flsLu/B6zSLzItk3k1C1"
    b"2Dx9K9V559CzSI1V0Pup8RZP+pDcwPOe09EjrFVkWWheKW7KpScCi7rjF5FAsgFjxUD0JoJVyfDZV0Q4/moy2EXXs+lXnj3oa4vShaMK+nBTWNDA"
    b"Dx/cYfvmPpbNcU9fOtuZJN0PFG+C5oqGG+r9nUVlxVC6YaX/0UfMH7t57u7ik+eCzz9zO4qF5bk72sftqOdudCftR+Plhu6iXaKnn+uBF9EQti2+"
    b"2oeu0ppXaTwHlqL/+hWLe3Zdx7uro/9cs+sUVm9b0gtYwxMXqqKFbRYh3bnGPTXhvQSXDI63hYOalbYm1JvmaOM8D52jw/M9MGGGFU3VeZVDvz7s"
    b"wXFFuZNd8DZGuZFuFNzVNUVeeCu9UK/D65F7tsZFgaycwOpFauWErBRgtYFauSArF7BaR63ckJUbWOVTKy/UXMnpjMW2psXlLnfKhqrdssu9Bqvd"
    b"Gh2aFZc7g4ObxKF5cbkTOLhIHFo4F4G9E7LHZz8il2KbO1gqkKVtPfmIG+9SQQJmh7l71RxxEYlbzRE3C5FBtsbdpeaIl0icao4oRaLIc97PxaKY"
    b"ehZbeE0AViix9EYYiLAlPvJWRTy6OeMNV9CF8gHlThUdKL9PuaKiKeX3MGRdxTtaFl91zVJ24/CH4qFezUhEmjyrf7ZGqcheGshZhmKbA5dwA4tU"
    b"4jON82idabxo5mIVGLtHxpJ9qVrmaiIr8MlkXup9V1CYPLVS3bMou9QpV00Ca2hojST4VK+8oFjwFhRLc9BekxsZafuEvhKtjfAiG3soGtpN+RAL"
    b"NMKrRu3mZXFFHffQpujSjV42Q5cu9LI5unSily3QpYJeuucpssud6WkD3fB/LXF34KvJaoHFW9EN+/FA//VvWdEGX7fE1x5Ialk9G95Cb2RYIE3z"
    b"1JG5TbAk1ZH4HCN6FrXjjPEzsMe4LZSci5N9RbBNvUderdj+7A5nLjcqYdvaY092/L6Y99Wdc1knl2c2NPQs7Vnf4izeNzUzwIq7V0uvmuJAi9JW"
    b"V4/66O7HXWOxJdnd/tJh22/4GDP03Kpww+z7erqRjsN0rJLqjdt2ISe8JR7spSfus2p7ATtcEVocxbs3odxe31BPj36T9EcN5U/WD2notXj7Q+qp"
    b"T9i/eTqeLqnDs487w/KK8VcOxeF5J9Hb99B3HzR4fvp12OcK+IV77vkxMczTcJQu5ONtVvD3g86leAnfXqOAJfzw3BmVIbkz6hLRf/dDcmY0HEU2"
    b"VYjcxTYP5OMt5FiN7OuJTxQf4rcQv4dD3ZbEcYdd1NCI0FXtUfQ+kFxE1tDdqz2XK/ASb4jCfjQ7oP5bjnP2XPEzeo6Ej3GtQSytPbq4jS4WedS4"
    b"2lDdOXmueoAe+ceuLPUuUjxBESxNhwIeRAE9n8OfF8vGi/eXK5BRY+UvNVb+UmN9sCxQ7soC5a4sUO7KclBWkmopmT99hIaS6o6iUUNp+Uqml4Su"
    b"lOJVoHjFdLZCiMoRggIKRMkoxEEpS5r/ayj/13D+r+H8X8P5vwb5vwb5vwb5v/Yv5j/aIf9Lr7H84yuleBUoXjEdKpJ/DAUUHPMPSlIO7WeMa8dv"
    b"UB2hOm37K6nTfuQrv8frP0yUlD8RtRpk1FjZQY2VHdRY/0GNFRvUWLFBjRUb1EyxQabRcOQRGg3pYplJYySqDAjyKRRQKKRQRKGMQjm03kco1Dzh"
    b"/pWtH1B9m7S3n6RvU3BH8R99m3+ibyOgAWZ2QGEZ6UouO9HGrsRdCaiF4q7kjZ9IszOjruRRWqZH/07LdIujlmkAVFfj/fk/V9+03LF3+o++6d/K"
    b"y6VW8T9Q31T2PAb1MtyfHrtAGvaraBjyKD2zdX+jZ7aQzL/8N+uX+dYq/lv0y/6/Xc8mW7RNpWPaG5p9HPzo4PxUIHNZE0G2ZH7metmNBw2O1krb"
    b"IWSTL/dPPb98k3lWYbs8RZ4XOcuA7mLlYSx/gJ78oca8qUnoRSXW9nwFjUlFYyIhhp7M8ndF76Zkq0psHzUVFp5vaHIj0GtFhMbm2xsvgq2lnzJq"
    b"jJq8LzaTiYa5bjaP3mQntVh6CjR6o5rhb6vrRexwmprj6BVCQV/Y6d6ueasK2CRDON5EdRX5FDBvE/1sspktcHRDg+0zHEN2rJE7EUomPuixSHjF"
    b"EC+kPiqLq3o9Novzez2cxWmQRVsEushbi6slV5P+b2X45VEow03+LsN0mRPn1x8ZVebSGM6SzF5DcyPwJqa+Wf7kTKap+Do73dvFOpHYpiuVri92"
    b"xLvTE9IdEw8gPRCx+tie88GlR7HkauDdNsbNZvIhZfS1dXyqoSH/RCieUuTyQsmx9iRXrC0NPUlbU8kzDQ5ND4srz4267JK6kPwq8txyI3yGFmXV"
    b"4Vx7bizKDVXS2JWOU24O8UnbmmOLxlVpO9KzoeFEYPoDOvMUKGnt+IzytSjyvE24qmx/DW9ovCUahZsX4W8rvPsAvRwrObxF6xvYM5x0NSr7WSTR"
    b"oVnPUmm2RhdEks3QBZGiN9YksgXcf4A1OFt8pMCqO3vuoRvG1rcnaVtFtG0pbR0JRzdsrsb3IWFqckkjDF8boQzJW2WjbYWcbnDocZnW2OrrHDJd"
    b"+y9nOueeY6bv1uNMW3qQTKpIjudR4o9zbJvZAzf5cmjy8vzb1t97RHdj64UCZaeruGVutk49cA2pHL3g3sc27Z6kdwHbm93FgJe6s4Aqx7j3N2X9"
    b"4fXgWbIWmMRaYF+Jy35XMYiXxCFzqZGztCDHddlqZjY8ot9E4sZfFZOwbkukya3CfQZL8bOZsrzEMJc3JC5kOYA6rJz5uBtozpYGh44a9cVECNfH"
    b"b5HE5CbGNHpmg6RjJ08HFGDas9IUFPSGsrhn+XfF2Hj+KBRcs9b1xlmOux5NVBtdr+JrDb2+jK/H0utf8LWKXv+Ir33o9ff42ptef42v3en1GXyN"
    b"+5PJU9SR6sl4UhaNR1x80H/hPngcgx5A6H+iAVGmWeux7SV8FsevDxoSPVOxr1TiK5X4SqWL/Br1DHXMzBkN5Sj65Q5JPfsvJjULJ3Xjl3+U1Kn/"
    b"/P5P/9iAJ71WkYnbZVkQR7AQcKphgSF1kUGpS4/XGS36VAP4tz/Gf5w2QalNTk6N11LPxron+DOZtBlKg26RMllnmGdJwvHWgn9lCPXHfhO5UG4K"
    b"9zT6P5wbyg3h/LgQdBUuuqvjF1r1Jl3UlOnhqfELQtPjk61mfZqOm6JL1mnND9uzX6BjIv+Fv0CVU+ajoq5VgL0TxR0cxWjmwfX/UIb+xZ8b5M8L"
    b"0BtQCegL2CD7yeNpeNBwH5l7gPUdW3dsgYwLINeX4x4pJ09A/GD975TD/9T8GXU0X156af4KZVxZRHkkYD64FwCWHaOoLAF3wMISaTx28F/E7I9T"
    b"tJ+iqDpN0XgW4gcsOvto+RXMl9oHyjgH3AjpZgKqAGMBUzgzF8+lciZOh/78uAQuGf1xXHCqKTRdb4k0pcbrzGaO6/GIeiLya+fEKdmtx1F/2H5A"
    b"OyeJP3/EVf/AXynivg78Uf7EunHwxzXGXdTCgeNhg4sDf0nG1yLu5sDXyfh6Gc+X8Q0y/oKMvyjjnzhJ+V4Zdwd0BmzG2uvdxz8HHJ8tBUupPxZn"
    b"IfCmwPfJ3EuBs3TOA28O3CbjtcBZPt2WScO3Bd6E1ZHMXSXjgTIeuUya35hl0vSTgLM6TpeFXwGc/VYCZ3WeL4t/M3AW5nXgrLUVyPhWmf8dMvf3"
    b"ZbxQxvctk8r/mMy9VBb/KZl7mYx/K/N/XsZ/kvFy4Kx9/SZzt8n4TRm3y9K/JXOvlbnfk7lzy6XuLsul7m4y7i7jXrLwbWXcW8a7yLhSxn1k3FfG"
    b"ByyXyksl48Nk/v1lfKyMBy6XtXcZj10ubZ9Jy6XtJR14W9aeZe4FwFuz9ga8C2sfwLuy+pK5e2dK3f0zpe4xwHsCzwTeiaUPnPXNpcC7sfYFvDer"
    b"zyxpeBVwNj4IzJLKOwS4K5OfzH9sljR/K7Ok/VF+llTeBcBbsvtVlp+yLGn57cB7MXmtoNyH5XeF1D0JeH/W36yQxr9vhVRe5cB7sPshm3L2TPQH"
    b"3o/FD7wz8Jxsaf+8GXgrVr5saf8p7y+LZP7Py+KvzZa2L6+VUvmogHd8TPylf9M/ye9veX8g75/k7T8S0m8HfO7cOPT6ksDEh3h8gi4+GaFRa47X"
    b"Jjfamy0JiCeL3JKkNzdazJ2bqDVbHHmaLt6SamI2KN5kRubO1Wnj9GK8i/SJlrmDOSkfIuNDRW60mEYMQ2jSmS0mfbyF2VsN2mT9PIMugXDmiguG"
    b"XwHFMVECemGz6LgAdM3zqP8ZyxHlsgBk0R2ZWc9Qf6lGnUmL8o+vB/K0PfVHjXTgQGSgvfYmbv24QdCe8WTKWBQHPiSDRzgAt0s0wF+GcA4yS3AY"
    b"FGgJuuiH3PsjMxCZQcj0wuFQoLEogt7oegkyc5CJTUu0aOOSdX3Y/ZsWJ+NYqH24WEuGUZeayKy5WPyKnKw0W9B7crxynlVrSiBusVgshnmN/tJw"
    b"/SOpIHsrrrA+zJ5UHxUXCiD3EZugS9Raky3K+FQDc1DGJ6earSaSt1jcNrRPCA/xOwbXW6jM+0jSf6Sz6E6z/7hYsD+9yWJFkkjQm43J2nhdis5g"
    b"UaZojaycuiTl32RF7u+RWXJwf2KWYuNTjRmPExpOx5pgUZp0FqvJQKopNlTDxU6Jjg6T1qvYKqT80RHj9s/aNbR/RrnY1BSDXonbkFmPW0Vso5Co"
    b"T3n+5O6znpH4iE3RGrTzdAl/J1S5v8fWs2P9yCQnie9h+T/BN26/GQZtCro19Aa9RY96jsU6kzIReWPlZO5aiw695znmz8GXYzt+YnIPtdcn+36U"
    b"HP8mfsn9bkky6dCLT+NtL/Znyh49lBIenzpXu0irh25UtB8bwNP2Eo36FWWIzhxv0hsdMqgMwuUITtaazQ6uSFpK34fc1XgeDgKClUaPkjHFJ2XI"
    b"o1YGp6YYSbubFDcfFV0Zjqf6GtON1RpSDRkpqVazEtWPzmxErbGP4zvvKvp8iwXcDFgGqFxNMROwDNDrOYqRgPmAZYBeORAvYBGgVy7YA6YD5gPu"
    b"ACwCdFsjfd5rOSOnR08UPM8wkFuErg0I2YzDQC4B+bCgKwtySSE2ydxg9D81fx8+EdkkO4QbgsywfzPckH8QLhldxSNfychlMcm7HtkYJPEM/hfK"
    b"//j4Urk4FCaV5NIiy6nqH8dvRIhT0CF3M4onidhrkdzNElkP+Yfx4ThMxHaeJLzqH4fPQDbxKB//XnlweDOxTUR2D0v978JTGxMqxaNy//fh04kE"
    b"tGKNDPlH5cfpNcZhQMyK3HWIMz8JyHXRI/L06Phw2HgUB64JC5IIkwvOVQqSjJXImLUl82PKin86VCLLQ/FLc5iAbLWkpc5DbTIVhfjfi8+xxEya"
    b"0rvIsfwJXBpIYajYSjluAYnLgP5Pfqx9HAqH08Q/nAM2t8n97f2JbY3ILhWFwTHhGrSSOB7upWjarHQsL9J45XJB/SpbdzHpxumTdWqj3qx+OiqM"
    b"vPeT0wnEx3awCV2hZ18UelroUw2h6eL8IPYXHhyhNUaRMS9xEe3x41L3NHqERKeGB4eF4DBtcHpGY2Rqsj4+Y7yOTe5G60wpegNZb4rQWZJSyQtG"
    b"LfTjbnkUvQF9AeejEg7kJnCRUI7F5I4O5p4W6wHfnRO5KRL3aG66fBJ3HczPAboBugN6AbYF9AbsAugDqAL0B9QARgPGAiYDGgEtgOmASwAzAVcC"
    b"5gA+D5gPuBFwM2AB4A7ATwAPyuI/BngK8FvAckA7YC2Ty3qQA6A3oBJQBahZL30/jgEeC5gEaARMB8wEzAHMBywALAQsAjwPaAfk8iFfgEpAX0AV"
    b"oD9gIKAGMBIwBjAWMAnQCJgOmANYAFgoi78IsAywHNAO6LYB8guoAgwBDAeMATQCbgYsBIyyGriIVAMXbdVx09G7eXSSlRtn0nNRWgt2S9BmcNid"
    b"IP4hf2ZMkF8DvQL7JKuJURRedEDxWE3AJmgN3DhdHBehNaH72IQwg5uA0p9gTebU1nlclM7ITYq3cE+npnEhungOwqBBcgYOZyIXePszPDIlfYFJ"
    b"j/tDFAfpJFE8xB3FZTXDgBnFadGlxOlMkE8UfypmKA1Ha5yeyNURqD4jqH1ExKCEhEEZrJhcAvoNUEagnxJfZGSAk0YzOiVlNF5pgnRJf4vCk+cC"
    b"Xt+1kp58Ovo/gfAkZINkRZ6B2D9+irBweFRJ46XhGzmNxyza0PgMEjtOjN8ks2XpNdrRdLFPqb8JiBmIfx16DuF8aDksHDUZkVGeQfzRcmJMJu5W"
    b"9JTF8eqQTyRv8hznUL+aip6DSM7kyc/it5JYM8R0TA42IH/C8XgLnjckfb34HKTp6xzyjfPRGJ7mx0qe05yYLzrOiCNPPGgXJJ+poh3Nr9wXy7/U"
    b"Xs3RxhIJSPMdwQ1CMk1A/2c45CcB/gZwSuIH/ylFmwz4Q+0J/Y1GqaSg//HIt3F8gp/vU1E5GtcO28N8oxM8P51gvcgb5pk9YP64GczLu8N8ozvY"
    b"ucP6VFOYV2Vu7SFse5ifdoJnswfMr7YGg+27g/1w4GrgwcAjIcwUsI8CnA7xz4C0k8E+BeaUjTA3a4K8ZkJeswBXgH02xLMSwm+ga/fcm8Dfhnxs"
    b"hXS2g/1nkK8z4P4DuM9woXOK3k0b56L/88N1Iv/zFf+U/+BPg1rQk/5WPuJP6iPL4U/xD/8cw69w+HP6h38srPL/+/rPzFqRvXLV6udyctfkPb92"
    b"3fr8DS+8uHHTSy9vfuXV115/4823Ct7e8s7Wd7dt3/Hezl3vf7B7T+GHH338yd5PP9u3/8DnB784dLio+MjRYyXHT5Se/PKrU6fPnC079/U33373"
    b"/Q/nL/x48aeff/m1/NLlK7/9fvWa7fqNipt//PmXvbKq+tbtmju1dXfr791/0MApnJxdXJs0dWvWvIW7R0tPr1at27Rt176Dd8dOnbt0faqbsnuP"
    b"nj69evfx7duv/4CBfoNUg4cMHTZ8xEj/UaPHjA3ghUBtXHyCLnFekn7+guQUQ6pxoclssaYtSs9YPGv2M3Pmxj7e/dklS5ct/+8u///z8lcHBYeE"
    b"jhuvCZswMTzi6UmRk6dERU+dNj1mxkwq/8e7/4+Q//+IHlDR+PdPf5IeUNH45/QP/xp7QMdyK/+NP7dHlLk1iV8l8rboj9li1toh/4p/6Sf37/Qv"
    b"/nlxchsFeV2MfE06L83mlf/JvC0dOZofmitmPzwOGZdsVmM1Wu5h+3Emnc6Rj9dZpmmTrTq5vyhHe7YmrdJQvc0yQPaeHbhTum6t2SnVW4jcKdVD"
    b"itkp1WNI2inVUzDulOqBpO+UrnNn7pTqMeTslOpJ5e+UrvNv3inVCygA7sH0mHbK9CB2SvUq9gFn81ZFO6V6AqU7pXoBZcDbMD2CnVK9lfKd0nV6"
    b"G/D2TM8CuDfTO9gp1Svgdkn1KNx2SfUUvHbJ9Fp2SfValMCfYno/u6R6KqpdUr0Mf+DdWX3vkuppaHZJ9U4id0n1QmJ2SfVCYndJ9WCSgLO1HiPw"
    b"vqz+d0n1PjJ3SfVKcoAPYPUPfCCrf+CDWP0DH8HqH/hIVv/A/Vn9Ax/F6h84z+ofuMDqH3ggq3/galb/wINZ/QMPYfUPfByrf+DjWf2/TzlbN3YD"
    b"PoHVP/CJrP6Bs/lJJfBJrP6Bs/lMFfBprP6Bs/nLQOAzWf0DZ71IJPDlrP6BK6ADiAXuBNwI3Bl4JnAX4Gze1RV4Prg3AV4AvCnwQuBuwIuAN2Pu"
    b"MH/VAngZuLsDLwfuAdwOvCXrwD6A/gG4F3Av4ErgrYCz+eTWwNl8chvgKvDfFngg8HbAI4G3Z/ID7s3kB7wjkx/wTkxewDszeQHvwuQBvCuTF/Cn"
    b"mHyAd2PyAa5k8gHenclnN/QPTD7AezL5APdh5Qfei5UfeG9WfuB9WPmB92XlB96PlR94f1Z+4ANY+YEPBL4P+CDgpcCHAD8PfBhwG/DhrH6BjwDu"
    b"tgf6E1bfwP1ZewY+Crg/8NHANcDHAI8BzgNPAi4ATwceCDwHuBr4ZuDBwHcAD2H1DTyU1Tfwcay+gY9n9Q08jNV3IfQ/rL6BT2T1DTyc1Tfwp1l9"
    b"A5/E6ht4JKtv4FNYfQOfxuob+HRW38BnsvoGrmPtHfgCVn7gyaz8wLNY+YErYABiB+4CnK0TNWUDlA+hvwHuBbw5cCVwd+Aq4F7AA4G3AR4JvC3w"
    b"WODtgRuBdwKeCbwr8M3ABwDfAXwM8CLgPPAy4MHAy4EvAF4LXAEDKrePQB7AvYE3Be4LvBlwf+DNgWuAuwOPAd4JeBLwMcAzgS8Ang9cAQO0ApYf"
    b"4IUsP8CLWH6Al7H8AC9n+QFuZ/lhA8CPIT/AvYArYICnBO4CXAW8KfBA4M2ARwJvDjwWuDtwI/BOwDNZ+sA3s/RhwLiDxQ98H4sfeCmLH/h5Fj9w"
    b"G4ufDUA/gfhhQOkFvBlwJfDmwFXAOwEPBD4GeAyLDwaYSSw+4OksPuA5LDzwzSw8DDB3sPDA97HwwEtZeODnWXjQjLWx8MBrWXjgbnvBPwwwvYE3"
    b"A+4LvDlwf+Yf1AM0zD/wGOYfeBLzPwzKz/wDz2H+gW9m/mGAuoO5A9/H3MdC+Zk78PPMHQaoNuYOvJZxGJC6fQpcA+VnHD6h9GUcBpD+wF2WQPmB"
    b"dwIe8yl736VrIHFk1YcjukCO6+kaWKmIhzWMBHBPgJGmDlZydJwBkPpL5PSANP4k8E9XzTjkaga0wOdiWnHdnupLJANSbgRuBP8msDdBfEmQjplb"
    b"ALgQMI2gBVagLODPCqjnEoAvADnoIBwrF00vGeJJBp4I+U2DcibBGpEWSY6Go/lKgXi1KAQtnxbCp0I4Pfgzg/sCwAzIxyLI32LIvwXkQOOZB+lY"
    b"gFsg/wugPlJEuWiBGyBcsijvBcQ9g/jEujZpEv0UrDETJb43xRG9qyDxPSie6GGEiutZ8WReJFh8L0kg7iHie1ACmUUJQSE4sf0MRLExPY1EMvsy"
    b"TnyvSiTpjxPdk0j4MPHLYdyeBqJWOhW4nqQfJuZHT7RewsTvcw0kvafF8AZUIszZe5iRuEeK7kYSPkhM30T0SqaI/k0k/Sli+kkkvxrRP26PWH4T"
    b"Rb4QcbUYP26f2J3JwwJ6KhqRmwhn8VkJjxTjw+0Xly9EdF9A1hcb60tH8j9DTC+ZpBcmyt9C6o+ln0zyEy6+dyYT93BRfomkPsPE/KSR+pomvtcm"
    b"EW0wtbiSiu8HzGeSWPBatUG8PxzbTQrJd4RYLguZd5spliOdyKWRLybhGzm+vxz5ApLP8WK5qLbeOLHekki+w8R8p5ByRojlNBO5NbYLOh8YIcpx"
    b"AcnvRLGdLyDlnijeF2aiTTdRTN9K5DD1ITlYSLqN7SeOlLsxX0aQN+PzSLkbuUXmboH7o1EPyiArZ7KMmyTcLIsvhYSPEHk8Ked41KI4sR9xrEfa"
    b"nzTGQPsV3OJmwP2vJy0sAlrYQpBMEEiaags21mMKqaenRTlrIb+TJf1JsHi/0PX1xvzpoN5iJP1JkFgvtH9oDE/7h0Z3A4nPsX+wkPuvsZ3Q0kXK"
    b"6pXe1439mON9EExkkuzQzhrvf9rOgkR5O7Ybx3BMbqEwg0XlEiq2P/r81sj6XbWYbyontdjuqJwa65HKKVisB8dyPpz/xnKyfEVCiWi+wsX7huYr"
    b"SswnzVe4Qz4MknRpvsY79D8mSX0lQX025jMFjSUaa4ymHyK2H5p+hFifLP0wSfqN7U0Hz7MpkvTDHe5XM6Qvr3+ajyiJHCIcykXvy1BJOpGieyL4"
    b"D5bI/9HpaB8qb7TYfnSyfpSmEyKW3zFeab3SeKX5nyT26zTeCQ7cTJ4DoQ71YHZoGTT8DIfy0noOksl5kkN4w0Pho8R2RMMHyeopUoyf+p8gxkf9"
    b"Rzu0fzNp/1Mk/sMd8kPlNl12fwRL/E90cDeQ9DWy8oRL/Ktl9T1VLI8W6kEjK4/UfbKsHoMcymcm8pkm4RqHdmAmrSRMFv8Umf6sBiRkhnEjmzcO"
    b"ks3Ts3n+gmOUL5StQ7FfIbifZ/P2wH9k8/TAP2Tz8sAL2Dw88PUswhLKz7J5duDfsXl14F+zeXTg77H8Ad/P5smBH2PrIsB/Yv19iXSdIBM423gn"
    b"H/hhJg/gpbJ1ELaOUgjur7F1C+ALZOs2bJ2nHNzjZet64vfwJdJ1C+445UuZfIB/JlsHFL83B/dQ2Togm1b0Py5d99AAf062TsjWEWPAXSNbN2Tr"
    b"ikngvoW5A9/A1pGOS9dVNgP/mLU/4Ltk6xzsvtgH7nmydUq2jll6XLpOkyNb1zwP7u+wdSHgp9k6EPD32brPCcpPsnUe4C8w+QI/wOQJvITJE/gn"
    b"TH7Av2fyAl7G5HVCuq6UA7yIyQv4N7J1WLZOuwPczzF5Af+ZyQf4D0wewL9k8gC+l8kDeDGTRynokzN5AN/K5AH8AyYP4L8yeQB/kckDeDmTB/DP"
    b"mTyAn2HyAH6JyQP4RVZ+4L+w8gO/wMoP/LhsnZStq54vla6zbZati9rAPVm2bsrWWWvBPUm2Ls7Wzd1Owjy9bN3Tj8kT3M2ydXS2zu4L7huZfIG/"
    b"y+QLfDeTL3D2HE8C/inLP/CDsnVItu6aA+45snVRto67+aR0HXKHTA9gx0npumiRbJ14H7hbZOvsbFq0FNz3sPo5KV0XLZTpGdhOStdd2bo1+0C/"
    b"9iT7vkS6zs7W5d2+ZPNmUr0Eprfg/aV0HbdIpsfgC+6bmDyBT5bpMbBpbg24T5Gti7N19RhwN8nWvZk+ShK4p8vWoUez+gX3FTK9iVaydWa2rp4D"
    b"/nNZ/QKPkq2zsy+idoB7hkyvgOkh7AP3eTI9BKa3UAruiSx+4OtkegRMD8EG7imsPoFny9bVA1h9fkX5atm6/BgmL3BfKdMzYF+d+YL7G6w+gbMN"
    b"ETTAray+gE+V6aUwvZUkcH+J1Q9wNm7NAf6yTI+F6blsBve1Mr0FUc8C3JfJ9F6YXsy+r6R6B3aZnkzpV1I9hPPAN7P4gD/P0gf+FpP3Kfg+SaZX"
    b"w/RuvME9RqZn04HJG9xnyPQmxjL5g/sqJn/g25n8gbM5ziTgr8v0dpieTzq4z5Lp0TC9mxxwT2DyB36IyRv4USZf4IVMnsDZztXngX/F5An8hEyP"
    b"iOkd1YL7bE46r3+Fyfs05UdY+wb+BZMX8G1sPAX8FZmeEtNrSgL3V5l8gD8j06th+4nkgPtimZ4K08vZDO5rZHo0TO9nB7hnyvRqmB7QPnDPkulR"
    b"Mb2rUnCfw+QL3CDTs2J6WTZwnyvTAxrO5A3uS2R6V0xPy+0M5XEyvS2m5+UN7rEyvaNhLP/g/ibrf4E/K9O7YnpaMeCuZ/UDPJXVzxmpHmAO8MtM"
    b"/sDzmbyBv83kC/wjJk/gO5k8z0j1pGzAjZJ52cXi85K+x2rF8RPlceJ4SAtf/C6WcJ34fKBcL75vUj5fLC/lC8T+l/JksT4Yz5DwFFn+UsXnB+UL"
    b"Ze7mh7g0PovYvijPcCjvYlL+xUSrtHG+xdE+2WF+h87fx4nx0/WXOFEedL5YL6ZH56PiyNyNYzx0nUYnjhvpOk28KGc6rztPlBNdt0kQ30vpPJlW"
    b"HIdR3vhdVwLspqCT8GSxXTJuFTmdB06BnpiuA80TxzE6+A7aKuFxYn51oJerlfE4CZ8n43oxf5TPF+tZB9+JS+M3iuWj3CKWn3KrKE/KF8vys1hs"
    b"h3S+RetQPlpPqRIeL743MC53l4ZPkLnrxHkCxs0SPs8h/5gnie2G8hRxnEi5Qaw/yo0O5aNcJ+MmGc+QcLP43KXcKnNPc4jPQvLfyK2S8tB1KL2Y"
    b"Hl03TBTzS9d7EkX5JEI/o5PwxvbDeJKEJzrEb5K030ToN+Il6yCN+aPrNI33JV23bPzuka4/Obqb4L515Eli+nSdM0lMn66zacX2S9cB9eI4hK6D"
    b"6sX80HWOxvJRrhfbA/2efr7Yb9P1s3mivOh61wLx/lgg63fYug+zod/fLxDzT9fHFoj9VjLsgGGRrDsmi+2Drvs03o90fTBF7I/oOlZj+nS2OMWB"
    b"m2Tu9H6T8hSx/aXA7ggWybqwQWw/dF2osf1QbhDr0wD9R6N/s6Q/MEJ7NUjWmY1ieLquFCfKi3KjmB+2rsJ6DMbZHc84uyPpOrVJzA9dpzaJ7ccs"
    b"y49Z/LrBkTeWxwy7n+gk69pmsT7ourLZITxdP2AxMG4W9Svo+oij+3yZu8EhR2w9oZEvJO0/WbKOQZ978ZJ1DNMjn4dmeG4bH+mf2ic/tJ7nKJ80"
    b"mTwWkfbdyDMkIwOLTN4W6A8MknV/i3h/WmTPEwuMK0wit0jqk677W0X/VE/AKNYPbR3Wh8YdjvaO5aXr+mli/uj6e2N+6HoB7k/MMm6RcIPEf5KY"
    b"H8pTxPZFuVnsHxaDPBZJ1vsb03/cftBF3ZzEd0tXMm8/iayNTUVv0D6iT7tsn3P7cimvlbk37pDc4Pxwmo4/uou6pyx6z8dFx7X8vXe7Z7+6KDg6"
    b"pzvw4ZsW+o58bwfv4BzZJuQb0b0XH/eL8JczL8tGoCwDgpSXC48tAJ31fKz/qeT3ncy9TOSvvoJ/J2X+S6T+a9ez6WruftNHpV8oi/9PGa+UcS+Z"
    b"/BvE+rwajdPfK/r/9vgBlL9ckb81ubJpz7A4obFlPFM6LHOsIK9TR3E5ObxPOfzy3/xiFg5n/HbPAoyxm/ZbMBakbXyWYMSwLIyRbq+txFi08MFz"
    b"GDPz5+RhtM//fB3xl918A8byvXtfIP4nzd1I8hPV9CWMZUc/eJn43zrlFYzKutuvknSPvvw6Cd/E/02BLDV9/xbhigMFxN+l594m6TpN3UJwXvd3"
    b"MOa3+oNgpmLfVpKu/4p3MXrtn7gNY2B22+3E/+afCJbdfWcH4Tvnv0f4e6qdkA+C3KsHdpF41y57n8TznfoDko+FLrtJPhOOEyzc/dweEo+vD6lv"
    b"e++VBPO/vkJQNSD4Q5L+sC0EYyu4j0h8U+YSLE/6gmCkqvPHhO9IJ6j65juCBXuGfELyx68nqMyqIKhaNJ60h9ju7xAMzHxAceOMT0k+nvmEYOHP"
    b"LT8j5WmrJxirOEpQta3LPmLvnEZQ5X2WYODVPvtJ/lMyCRbsPr8f5HOA8Lk5BI1lvxIsvDfic+L+21qCqtzfCAbeGH2Q+HPbQNDrt6sEC5aO/YLU"
    b"03cbCHI3rxIsKB5ziMQ3LZ9gwa7fCBYV+R8m/l96nqBqYDnBgiMdi0j8k4IJxn6RTDDT/SWCXMBhgl6TbATtQa2KSTjv0QQzy+II5s/PI+h17WOC"
    b"qnE/UZ7jcoTUx/sDCJZ9Ek3Q/tYSgpmGrQQLlacI5n9afQTq8Sipp3VBFMv0BDNr8o9S+e8jWG7/haCqxPUYKceyAQTLukRRXpBBsVkBQS7mOEHV"
    b"8zcJBm5rXULr0Z9g5PNzCObHrCQY2GInQePWs5T73CZYtqbTceL/vECwzF1HMNN3DcX+ewiWt/uWul+rJWh8u+sJYh8URDDwVCLBgoA8gqqX9xD0"
    b"uvANwUjnWoLK9l1K6f0ZSLDodjzB8iPPEeQydpVC+yNYUFBF0Ni6Pel/C1NGEcz8aDbtjy8tJxhZt4Wgsb6E+rtmI2j/osWXxP8yP4KxfScTLDhk"
    b"JmjkXyJo37GPoPLBjwRV/H2K+m5fkfItVxM0ZsYTtCevIlgYsp3ypicJFn16g6Bqsvspkq8fBlIMm0QwcLuRoKpyA+V9PiaYGfYtQa+Y26dov9j+"
    b"NMnv6JEUW8YQ5M6mEzQueYVgQfsDBMve+JGgvVU9QZW58xm4jwhG3p9FMLb3EoLlY1+nGHiQYOaQnwiWtbpH7X/pfJbwV8YQLAiaRTDzwmKCxjmv"
    b"Esw/t5+gfcgF6m9FLcHI8hZl9DnRmaDKpT9Br9zRBANdJxAsT59B0H4liaBxXDrBzILnqP+ql2j4Mduov2f3Eoz85BjB2N++oe7uVwgW9a+i4YIV"
    b"50g6U7wozuhGUBXjR5CbFECwLCCcYIHPLIJG5/kEI39Mp+Hee45grPEl6m/Qu+egfyBY9NIRgoX8OYL2X36l8Sz6k4Zzu0/DbWjxNYm3TSeCxrW+"
    b"BL24kQRVC0IJlp2JIsj1j6N8uZFg4OllBGPbrCWonPIawYLc9wiW7/+M4uUSgoUu39L0ul0mWDTETsMJD2j6Ie5kvFUY1Ilg+Shfgl79RnwjyMdj"
    b"7Lde+VGPg80/CvjWw2+o3vPDgOlfL7N5bDoToE+JGxNS/U3AdH7Euzdm3gpocfjS2KTgYwGt3j0eezq3LuAtv27K1Lj7Aae/+HFf3qTrAe1UQX+d"
    b"z+H4DzL6b2vj4sYf++bPog4vu/JOYd9+sGjCBwEtVSPtQlpL/mhNk/E/xF0KaHswotspRRP+8O81k8urbwRUVHd6qsXiZvwJpyJj7jtFAZNPTOc4"
    b"Py++peH0n9ysdvyevc7Gvqt/DUh5Z8TH+6d78ZNuNJlQOrEN/8HBt9/8Mbg93+/GnU+2J3bl/7p3x7/8o5qAHLvxePT16oCPvxzdrJnJhd/+TJ9r"
    b"641d+Wv7Fy5689dufGyT5tsP93HjaT7a87PmzPeqGdmEnxi3pLLN/Nb86LjMMx/xzfhfNra7fk7Vlh9csN7La0FXXl11oMXrz7Xn+x/cNkfh1hCQ"
    b"PO/46YBP+/IDdh07OMCpPx+i+3lpWYe6gDdHOk+PDWzHx3ZevDHvnDu/7L0lfXQfdODfm/tWSUROK35FWZPYY6068LVug8f6NRvEj77U/0pJ2w78"
    b"q5PM97d/3pvPXlm+d/2t+wGbWkSceG1QT76Ne4bGZq4LMMQcdzt46il+84Qpddfbdef3DR48I7DDIH64f0KvvLOd+cw/8rrumNuN/+1C37qICT78"
    b"Rvce55WbW/PNrri8qGnRj3+g27ZrWkQ3Pn7yiI757t35EX1mPEj3rA34sktpr5wpXvx8S8rSqE3lAVQ+3vzYF0Nv7ihswr938Xbn2plefLvvpva+"
    b"e7kDf/i33YdvzvDg3xGSfhyU15UfOXL0/Z/3+fAurXdrl61ow7/leT3s2ecH8F1nvNzOfqMvP+LZwYZtOzvyU5uYmk0z+fHR7y++N7RLb37KFu3Z"
    b"/ol9eVWfY61Kg735EV/NbPF5gpLfquiz0n1Yc/77jPV7p67rxL/6xpzXuw+8HjD//nKPq/EC3zZ+8oWWr/nx7sPjOub37MtnzUn3z0kdwu/Ztit8"
    b"/qwxfJe0dT/N72EP+KPT6ME/TBjLd1hrXmJLaMd7J66pvLl+KJ+Ytuj2my8E8PsK1trHaEbxvWN2/tny5zH8gZFOM34+Noo/8WVF+fXqTvz7Hn1W"
    b"RJ0Zzh/Y3y/KMmkUH706Z1OfYU15+8QrLbiZ7lCPffja5//4pBd6yyn4uupM3jlUPmtzdz/f7vyX22cMrTZ68L0Cd7RZtrw//1Ru96MG1VA+0pqH"
    b"H598Qtcfnh9eyPOWjat6lKaN5q+s/mXK8ZYB/J6Y1eWntg7i32xe9PWWlWP4c7OOVBW+q+RfqZnVI/b7AH6k/bVVnh+68Ze+yt/bM4fna156qrpV"
    b"mxH8q55bZj/XzY9/d/+oMNOmAfzlGH7xJld/fpjzWzd6Vw7im01bN+N21Chec2xabWrxCP6Wtsqzx1c+/JaogO+Ul4bz06pytcunjOY9X/+24d40"
    b"f/7HH3xX+Lmr+PJfQzaWtakM2DbjRst4r158qx+GeKb79ebP1np1usD/EbDq9MRlE3Q9+e4fZIalz3LlEwwffjtwUHfe/faoCx8cG8nfy1wYt7KD"
    b"L68Nu3QibvKNANr+BvM5aW/3jxg7ks8KuF7+rq0fv6d7e/vxwn584qyfLXlPqfiN0Z/fTFUO5LlTk0x5n9gD+l7WtuiWLfB7DjY99nKn2oCdn33V"
    b"JdmX519s3iOsRbwvP3vAluJ2LRoCxjXrci00eji/KqVJrerqGH5U8gX7r6/04rMK13+46tQIvnTHU1zK+GF8t2/av5kjjOSf65fh4TV9KF+j0O7O"
    b"ODeGv1xzdJrXO+58vdvrcUbfAF6Y93Wm/4HR/Lalfb8aOmIA73Tjr1f8V3bnr7op3zh5agwf+c0XIa6cP39pfmzvIxv687/2/7T3r4v78ScNK0on"
    b"pXnz9iTP3wMmdeOvbMqwfhl7J2D85MxvliXeC0j9dX7HmqEj+QXZfLXXZ4P4Nl4JBww5o/hOz+8pS4qqD1jYd21n/fPDUT5Seug2Pgh4mROaLIsZ"
    b"ynu/1drpmvcIuI9G8BNi3VZuayrw3aM3/nZ42Fi+hUrd0v6hPx/f+fuVQcECP8Iyak6z+NH8Lx33T1sdNIzfduEjxQtfjuC7vNhv9Ar/PrzqhQ4t"
    b"c1qN5R9MSVn7U8BgvsP1Hrnf/Yna6c8LVr4woy+f18dvbsRFD/7Y8Cb9Kt+tDBg2dkCOPWgcP2d8zfbX/uzH/xY7IXv5xN68X0bw5SCPvrxiUhs3"
    b"ZZ9wftbZ79v7pU/gNYk/ZsyODOG7n4648e174fzB75bEBSzty7fZebBu9odK/ue0s/HKWYN5TZ+d1Vez+/IbrzfcSggXeM+ZtiUHDo3j9217+r7+"
    b"9TH8rq1zs9+d358/94dnxtFTwXz5pMBj4UV9+TfOWxdPNAfyrduXH3MJ6cxv1Jw5oisJ5E8Pv6Bue2Io//SYBVNf2GoKCP5J7dzsrpK/deFKM+N6"
    b"Pz50jUteTeeJ/LT37v465U+e/0L3G9dsQSj0DxF87OWRq7cYNLx9i3vlHt043nJTs+d+q0H8iXNbV3c+FM7r0nY8mFXYi+86oVPzI2fU/FuvBTaf"
    b"e1rNGyN7l04bEcrH9vAdfn7ZSP7r/YGqgx18+Kq/Mp79a10gf336T6NST0Tw02+5b3/RJZx33/bume+zJ/AHppd4GL9X8c2/sLVOPhnCt+t55cWO"
    b"AwL4oBVz23Q/0YNfavkxgn+1D99/u1r/Vu29gMFulU7bw7rzF61ZSyZ+8DTf/Fr8A5X+aX7QnxcONbmk5l/oUrmif9JAfsnWizmVTUfzNabigcPq"
    b"AvnHzccoy7uhvwbB3vSeYnlRg9D6rmJnl7cbBGVtVrfarAZh78WC973iG4SFQRPe1IUg3rxnSE2vBsGt2xJ7cdMGwWldaO2J6w+EopuKj5ueeiBU"
    b"KA4sztz9QJj3mX3X4A0PhN8iX363k+WBYPldcXL09AeCudNPGRtGPxCeIj+E5Qr074GwZnXtle9/vy982bXgJ8WX94WLWfvTYnffF9Ysf6pn1Qv3"
    b"hWED9kV/uui+8JHJmvn+7PtC12/V6N99odOse+8M6HNfsBQZ1u91vy8cPxwy21B1T2jxmnPutPP3hGtfKV5KOXRP2HBpjuvHW+8JQWvqZ/bOuyd0"
    b"ObEQ/bsnrA7zOLcx5p5grz2qWC8g+wK/UXt73xPKi7Kcm7a8J+StXf1n9u164U6Tjbn9f64XnuVzdPeP1QtlB4rb1r1fL/Rs8O7/1KZ6IW/ojwHJ"
    b"S+sF1z8PXbmsqxcmdbZ9kvV0vXCmyfkJmpH1woXM5MARynpha48Lgyc2qxd897x9cHXVXWFO/sbltot3hc7Gkk7GkrvC/YrnBnXdc1c4FD8/9q/N"
    b"d4UZl1STr664K6R0KtumSLkrTFiT1FQ9/a7Qaasa/bsrFHQpea7fgLuC08TFdd+0R/YFCvTvrnBhqNemdTfrhIFJCzq89UOd4PT2b0+fO1In/Og1"
    b"9YbP7jqBzofVCQ1F6zwGraoTTPvca38z1gm7F11p8fnsOqH8+vf3CjV1wtUBry0/PqxO6Hu5LKxeWSd8l69oPcmjTrjr/fr64rpaQRhZuXjK1Vrh"
    b"G2/VWsU3tcLoBjSQOlwr7Kxe4Ln//Vrh9VxFTdErtcKEwl3231fXCvtfKDrYx1IreK/Won+1Qtsm6Ue4SbXCz4c+Wvzy2FqhYOsKxYR+yJ38aoUm"
    b"3rGZiia1QuByxX3XW3eErpNmTu51+Y5wy3Wpem7ZHWGJwu+Fjw/dEY7eLHfr8cEdIW/Upwt2vnZHKN2anhW+5o7gcfzVVm4Zd4QP3xv220/z7ggp"
    b"VsWRL6fdEcZ1eMZyLvSOsPaBusQ+7I5w8Jdxy3197gjNlryekt7mjmDMajG73OmO0CG2qn1sVY1wYmTwgjuXagRtaVbvbedqhA7Jxe2Ti2uEgE7v"
    b"NA/7sEbIN0WdG/t2jVBUljN6/AbknpTVPimrRug0TzHirYU1Ql2PyfNvamuEdyaMWTVpSo2Q0L3FjNKgGuGXojX7pg2tEQLjFIvu9qwRNu4enPRx"
    b"2xqhSfuY2CzXGuHewL7DEmpuC9fale2bde228O7lm0fnnb8tTPd6sX/OydvChrvjjx88cFsomqlY4Pr+bWHnqZ6V2jduC3/EZKm+XndbiHWNUUzL"
    b"vC2MXhA59o+Ft4XLU5YceDn+tkDnP28LD1Z8frXX+NtChectTbNRt4WJrjumNfS7LbSrvXyjadfbQsmxVpd6eCIeqUD/bguvhf8ct776ljDKddD2"
    b"8t9vCeEDfjoUfP6WYNjT67l9X94SLq3f9jP/xS1h1uEpBd/vuSVMUKR9sHzLLWFe2UdXRm26JWRqFD1cc24Jz7bdPf7S4ltCYuyMYWdSbgmvnr19"
    b"4qvYW8KXaScuX4i6JdRfiNPVjrslRPy5S9Vn9C3huW7f9UoceEuYPGNO773KW0Jb8kPhdS3PrWiK/LcpFBT11ULTPe8Grf+zWnB677eDAy5XC8et"
    b"Ozdc+K5auLbr2a2bTlYLU/v2vBD7RbXQdsyHbcZ8WC30KF3s7/NutRC/3HtAl1eqhXVuid/0WIvc/bPa+GdVC3+Gnjw3y1otaJr+Ur1WXy3U9ntr"
    b"7plnqoXi9P71XaZUC+PalL+fMa5a+Ojg9Fm/ja4W7nad/8fsQdXCYa/+E670rBY+rbges8i7Wsg/p1J09KgWYp2O9StVVAtJg97+YmVNlTDx3IO3"
    b"n66oEl7OnFjUq7xKKIgcqGj+HcIBWRH1J6uEViNnrqs7VCUE9ld84PJJleBaXP1Cl/eqhDdb/9ZX/WaV8K7LvlmmF6uENoU5rQtzqoSIM2/7311a"
    b"JQzvk7Uv0lwl9FF8v+TjpCqh8oVMY485VcJHizYseyOqSnjBJwz9qxJmxXZ4+TO+Svj14Kvp04ZVCf1aF/RQ9KsS0uu7Z33WrUq4OlWTmdGuSrhQ"
    b"NM99fIsqobVSgf5VCcZuxUtd7lQK4fuWj711s1Kw7BPG/HW5Uvhigt+82+crha5ZWz5ocrZSmFHe5V6Pkkqh7x/jAid8XilcOVA1b8mHlcJLz3bS"
    b"7t9eKbzZqryj4s1K4fUtz2dGbawULvbPzy5cUym09s5q5Z1VKaz8vnPHNYsqhQxzUG4TQ6WgGHIvcm1CpeDRxzr3qVmVwsnv7r+zf3KlMOZ085Zz"
    b"NZWCz/hha1sKlUKr0uHoX6XwftEfuXkDKoWhqmeuxfSsFHprtndUdULu5FcpZHopDtU3Rdz+wMv+wC5s6fXx3T9u24X8168uuH3TLrSKXTG1yW92"
    b"4aVx63coL9qF0W8OnxbytV0Y8+PBSQtP2oWF6rzV24vsQukbvW5e/cwu7L3pZxq0xy5s90pqnrXNLsRm79l28Q27EN1MMUrYZBcu66wf73reLqz0"
    b"CnLrvhLxG/v6vvWsXTh+Z3zz3ma7UN864/W98+3Cvfcqv46IswurraaCP2fYBZdhP9x5ebJdKElofyoszC54uajRP+Rv/IrPjvvbhU5zuu3doLIL"
    b"1/suupfgaxfcXJyyApV2YeTiySN8vJF/8rMLmZzCycWNrbs0rr8kp84brHpovUgIBjxqHADnpQIWAHIDAf2k56w+zr8qCc6NlfnfKfuFckFkD+o4"
    b"bhrRjmHrbQ/bz+bSuRHcMIShsHtyAtHqSUA+TXCWAt4XTxqq8UTXZ7lx3FBOxQ3mRnJD0N8I8nVXKLpSkzNThnCjuOHoyh/FF4Jc8AkMKi4YhVEj"
    b"FzUKFYp8BSM/S0lsQ9B1CPKtJv5Gkq+zBiM+isSmQhhCvrjC/vzRFY5jHHIJJfkIJrlQoz8amwr5Ho7+DyJ5CibfQoWgPNK8jSOhcRwjSB4GkvDD"
    b"UHojkG+cQ/wl22AUnsY2AsWFcz6c2A5D/kcgPpjkCIcaQs7twKGGETmMJL78EQ8m+capjEK2NDb8NepwxEORj3EkDhUppxpiG4x84NiGIlQR1+Ek"
    b"rVFEYlje/kQyS4mediqXSNZVtWRHw9lcBKqpeFKDZnDDNZxAdD+mckbxhJzZKG/JpFbxORRmxJ9F6YwgLWUwyZk/+SJNRXI3kMgpiOQ2CPkKISX2"
    b"J+UbSWSM63MU8jsCuSwV2+d/Vf6ixFNSZot6dHSPBNxm00AjziDuVq4noejZHVSrAIebroubptctGjJaOU6rT9YlKC2pykS9AWGSTqk1GpW6dJ3S"
    b"qLUk+TV/sl/mqIxP1pOzvZKTlVrLaCXXnBuvs+ATOKbpTGZ9qiHMkJgapV+sm/4I++kcIpOtOlMG2RdyOs5jlMN5OOPgTKEwOJ1mNpIuvRMw4pqZ"
    b"zUUSSSZwVrJf+jTYyVIPu9xzXPioLS2vvnRlwvpXV5p3/TVyiPJJUtAalHqD2aJNxpZiEU1Wg0WfolOmmpSGVMNAMz05LUIfb0o1pyZalKEJ83Qs"
    b"HDn1AwmPeytq7bG3rnQJ2Z3ULfF34xcljWmaF+iNRhS/3qCNx8eF6HFsf7tPZ5qkZNJzXRr7JKmvRvuH25yfrF8bwk2RnMjiBy0ujtTAXNTSFyHE"
    b"Wk9x6L5MQDwO/S0i+iH/TuxB0H7/62MOIffDf328wQ7313997GGy+/XJKXDiOVcWh7ZudNjphH3vkAQfRj7c/khjj09NQbc7aYJp9MZU0m+zok0Z"
    b"wSad1qKL1MYv0M7TheiMOkOCzhCf8egzgRrbmjoh4eEw6OYPtppMqKsAN3z/468cQ1BO1eguDiMn/TTGEpqG/E7RzdObLeQQjDnWlP0dnV94estL"
    b"PYNTx719rzFCtdGYrI8nN95Us84UkZqgSw5LwF8USk80aoxb+nwPReMAevpTY3sfR84JS4ATFaaTZ8I08nX7dBTTXLJ/yiR0jb8mn4J4KBdDnrJY"
    b"K0eNXMMRm0t25wgne8NMIV/I0PRCSK1p/zaNqWLsIWSfA/VDMU4hZdNBDQRzSaSF0hKbHxnnFHSF86Ymcc8l30eruafRH7aPIvpFjrFEkdjpeRcT"
    b"4ZSpR8UrjWcuiR1/i47t56KQePeMkL/JcSTp6RKJPHTkvC3dv1GGueQb8FDyRMb4NHIPJfprSSQVeVtwaJj09KbQdNyc9LhZNTankEc8xyNJ/eE7"
    b"XU/0ZJ/8ZJ/9UA9An+P9nlD3uF2FkD1f5oqu7Eu4xn3M6QblHL1b4TYPNaTpTakGfOzmdL0laRI5zd4cZkD3kgGf0SvPy2hOieREnzVyt1BUF2lE"
    b"Mxn3MykwHlESjWX6fE5AbBGRrwFdWUgPSZ/gSnKGiRJO5EtGV3Rcgu3+nVG3HwqHdYgD0FMvHb4yDUlODtYaphqSU7UJT6cu+r9etnD0Pz5VLZzs"
    b"pG2CJ8RoWU6VRGMW60MGSCZSW89ScC2R6YxMM2RCkBmGTAdkXJGZj8x0ZGKRCUMmEBkVMm2QUSDz2mwFtxGZtcisRmY5MlZkFiCjRWY6MrOeUXDR"
    b"yEQgMw4ZAZnhyPRHpjsyHZAJnqPgxiIzHBk/ZPogo0SmIzKtkWkxh7517Ua4ca6CsyHshvBVZJYjY0TGjuzWIpyKzDhkyhCPR6hCxg2ZQsTTtAou"
    b"FRktMlHIhCIzGJmuyDRD5nasgtsWp+DeQmYDMtnIWJHRIhOBzChkeiHjlKDg6uMV3B/I/IrMOWSOIrMXme3IvBIPb4kFdF9xN8DyMRSNTk4O75Eq"
    b"idpg0WgnrqBWwaXXPlKZUNSb2+fgXirzi+OQ69thJcYCmT9HthmF8a5DcnxCumTP9LpGdw26Ln2EfxyX4hHpe9c9Pn0bCrMZuRvrHp8+1hMsdHAv"
    b"Q9ePywOL0+kR+dj8hHwEjnHilHcVXG3dk+Xvf9dBDnelfnEcj5K/8u7j0/VGYTYjd+PdJ8u/0MG99O6jy47jepT8N8viDo2ervJC2Vjd0iWnv+ua"
    b"z5u0cBI1Xudyj+3VQ02mVBOnmRIaNTU8mnvOM5i8hqGucFyq1ZDArXQOY+8xU+jbC7KK1Jos6rmRJn1atHaemWvusuznrpsaqoRZC0deriz4ebPL"
    b"ME58qfGLiMKvNZCwXzjqW9EwrA2n6GSOnHQ2d8X4j8t/sp10STtA9u5o7so1X9HEycXJyUkB2W+9a9A8Ji/87bv3PQXn/adC4oa/YZ/tguoOuWlk"
    b"bm1hz46tKIatVQpuSlRI1GfLl/w6fI7rifDwEGVkSJCfwmFcS3Poh95D/YwJ+COpSeMjsRrtNyo0nrXo0i0++D+O66ame3dQu7kq/F23L7Lb21YB"
    b"dilkMB05U0G+wWZ2PioVl4/sdM0d7IagZ7EO9WlNmF06Ud19SgGcDMoV3IFliJsStBatD/mfzKDVKLgYhWivwnNokagd4e/2wY58Io37IF+nxvAk"
    b"7F0F0RAGu8W4DRHh1SuIPrqDPRksLED2oVJ78jl7Yb2CtFEHe/IZai2qRPy9qp9KFZ+IakPl5ERUvP2Cp0T7xASTrUn8pXZke4JAiV0Y8adBdt6N"
    b"dmTbmVipv5n0PcXRLpyENUrtiL90iV0k8Zfp5ETlQe3Ip9b5Un8x2ONmqd1M+nhwtIsm8e2Q2hF/ya5OtG70RFZEfpuRXaGTaEc+edW4SezIZ7a1"
    b"zZ248CaiHfl0PaSVE2n/YEe2l4hpBemaLPE+YWqSl1iJ3UwqK0e7aOrPKLGj/tKRXWxrZJdOW52bDyqDgnEf+mkcap/33FgbwA8XJ+5+M8SJF2qH"
    b"nyX4e3c/aIKkf27k5IOJMmTXHKcVB2cOoniMzA+5oZy4MnRTo7sTBzIya2xP2gezMaJwqDL95qUnzvPJwBVJvpX2M+ksxmSDzgcQnu20/VqSzT7I"
    b"YCsXZOfC7Ohzv9HPTCoXXEHnkeXcKSHqaLUP+Z8+tJ3Id/p+JrMp3kdF7p1YZOfrKtoNYc+MN1EelT1QMftgRU6UTV86mDcOIHPXeN6abmrhR+as"
    b"ucIgJCNklOg1yI5uxszxaCwyFfnXkbltzkuPFU5ResgYkclEJh+ZAmQKkbHr6SYegcgUIFO0BoVHxo6Mci1WikbmNXR9GJkilGYR3osK7x+F93TC"
    b"yvMoTAndCMZ4EoU7hdI7ja7PoviQKcLmKorzGkrjFsrPPeQHlVSlQGNPZPKR8XJGxhWNT1ojCaiQ2zDk5o/sxiB3AY0XQ9H4FBnVOAUXiYxyAnqW"
    b"hiO3aAVXMBWNB5GJRX1oJjKFyBQhY0RjwkxkkCzod+QzYX8c4JnAGbIfCpP5+Kc0h/NI9xG6SuNBeXiif/HLi3vUP8o7zcc17onh6JkE6D5D7d+I"
    b"jJez00Pug5B7EnLbh0yMzP3vfkbwnwn4EuAOwEOApwB/ArwpT8eF8tYu8vTlMy2ER+kseIbGlELmVZjtVINJ5m+6SW/RRZu0BnMiPasURRScnGrW"
    b"TdRlUMZOA5oOrpOMOgNyDE2fTnnj/C+14oJTo7XmBRG6FPG8IdGGnDSkDpmmjgwbOgQ/67nUZB1cOf60LvSmdwVjQTwHmdeReXjAIN67jvfzNuT1"
    b"C2QuIuOC+vnBrk6kNp3QCNgF5SjFqDXpgkypi8w6E0xpm2G0FpxqYgOnIQ5Dtie7Orym4zkJdZpWn4znmR29S5Ojh1T/S54dE4HnF/vh5xF+dj3u"
    b"h59hpP3A+FQJ6Ac4DnAaoAFwCWAO4OuA7wPuAzwCWAb4C2AVoLs7xU6APoAqwCDAaMBEwCWA+YDbAA8Cfg9oB2ziQbEtoA/gaMBIwARAI+AKwI2A"
    b"2wA/BSwFPA9YBfgAsHlLit6APoDhgHGAiwHXAe4EPAh4CvA3wBpAN0+IH9APMARwJqAFcDVgAeAngGcALwPaAV28IH5AX0B/wGmAJsDVgC8Avg64"
    b"E3Af4LeAVwFrAFu3gnQA/Vs5/ae9/qe9/j/bXjlOHb/QqjfpoqZMD0+NXxCaHp9sNevTdNxGjjxQNVpDQrKO+xEeI3gpdTrXUxGiS9ahhwp6DOvj"
    b"tclRunjyvA5VhBriUxN0kal6POfLhSGOUO6NS1eEpuvZzDe3XjFOb0ggqXGbyPU4vclMVm3Js3kbsXsavdjS1D9RNJ4KuFfBTgL8VOF4BuBnCseT"
    b"//YjZjUn4eBB1kQ0ZEDPoWMKHMzhUUifVebpXAlxCdfHmfBB66cU+FEXHMlxF/FVcCRZQrKT69SUFCSecL1Bp+YqZTbTufZOxMZgRqMFPJ+P7koH"
    b"m0lWi9FqwfEOcXpoNYAb+rBdWAI30sE2OglVSAJecYrCto8qCDdV5jJNa9LjB/Z0TusE6+JqC/IdZ7XosP/5zDY6A70gLMUsXGuGWR9uA+aoINZk"
    b"0gye1qbg0dXGRlvaVkidbZLbIrtPsd2k0Ahc5tP4GhdMnZBgwgXmvmU2iGl0WvQSV4ltoixak8VqpOv21dQmARolV0s5Li7OMUrDxRnbZKCxYgqp"
    b"p+aNPFqfolObSenwxFSyM06FNiMjuaYHSprJ9RQddbEShjUJ0L3oHGZADVmbjJisSasNCVFGvSE41YoGXGsc/EWFo3EriiKBW+dM1kFQpAt0CaQ5"
    b"EjeuwDnMHKKLs86bpzNFIlHgIdsOZAeiSDWNQ/ed1aRjbruRG2rV+oRgfKNp5+m4b53DgyNQJulYC707OIfrtGkP3Zzc/2rvO8CiWJb9e5acZMlR"
    b"QAVFRRwWRDAgICgo6gqIiCBZF0FYCYqYEBMmREXFvOQlY+YYEDPqUQFREUXXjBkVFfO/emd2wdVzzj3vvfvd97/vrl/5q+rp6a7urq7qGWamH0rh"
    b"xSdt166JcO356McUOPdx55SJeN0+JiEqPsJ5Diy3YyZGhIUP5wTHIntpynqFelP1OuE9v35KhRK40sKlNjs8Vriujw4NF/YSeIfl0p7BEXFgL6Hh"
    b"XErDRmlP8CvBcT97o3fSnvFRw4O5uCdgAgnvcn3FaR4xMZEJ3BEJ0cJGgruBKYu+4yPsUO8YPNq496E2KRlImxA9G1yJayKsrUHyiQDTCqYTYbbI"
    b"eFHWT7svyIbCcFqnObAQy50sMBfLE6I5QjFM3BQoBbfwgIxXVHg4FxQOi8DJovkHzUOnZLzDY2dEROO/ddOTHl2T8RZ7tuuYF5pkI+bEnu0GlsSe"
    b"7ZHMH1aOZGTpBkL58WAECMmJUoRDAlFIdmJwJLb0nzREaKCsaLi9Y8Q2gEbJCi+9aB82EY2mZNxraLSr51hXj19cF/3JT0+aQNLO1If/UiE2JW6E"
    b"/zKB+EDS8jiKMXjAMtSS8S1PbQZcK+jBGkuRJcvG5xyBYxFn4L8aIC5D+EUIQpaBZFkMklCURoo2sjgvl8D1pCCkpiWPtOIVkFaYHNKCY1osNUGm"
    b"D3W/eIkLQm+BjMKpK28fV7ikc+2Q6XLZasJy5ZGipywXn4vv+2yDfIeABtB504G/BDSWlq8Df6/TcSzf73ScoPtBQV8W6duoIv1YbYEmVyMIly/8"
    b"7uUIhCaPhPUN5Mco1MWTwSZUZZEqtEUV2qLKUuIK5XgppBjGQDI2BCJUpJGKjTpSeQN9wJRFTMjLhLxMljKXMFZGxvE6yDhMGxnbaCHjet1WqLVW"
    b"vZrJps5TRCqesmwFrBtco4p0GTgOoeNAmaALRoIB16dsvGeYPNIMA/KWQ5pQhyaLySW0ZKCfDyEtohLJ4jxCfYFsZJCqOujb6X4FdUwVjnVBquvh"
    b"mKEyMgxjIkNvVWQIaYaxYv2gXBjDeCg7TBppeUtBHQykJYAytBWRtrcy0rZRQtos9VamoEu1MlcpSM9QCnUhDIV6PqiivgNNmCkjM44M0otXQ3pQ"
    b"jx7Uowf16O3RElBtUYG2KENblJBmLNQpTFODNCakqSLNPUyugi4D6dZrkqK+eQw2KQezx2sqIURCXhrJx0pzpdgMUjLvYDg+GagCjymgggqBVFI6"
    b"+rkQ0iqBpKcRQiTkpJCcMy4JeKEdy/9gx8K/exBSiKGNZAluR7+q0fNBVG5SJEIbgLZOo3pfT1VoS2QieJ2WeCqtexT19yM9I2lkZKOM1NYrsvFx"
    b"ZgIhTBfQH+hxoD+cpUDZo7iORZDeBHQe6jADz66mKi22UVEed0j3BKqg9SA05JEG1KXhqdyqKJDnygXJsikbAPJWAhtQRIasDhtQ0yCQUgisJkEv"
    b"uwSqjHj6wz6EriLSDQPyVkC6MFd1WZqt6gI45xd6HAXPezauQw81GAdputwgKJfodA6hpwj2ogT2Aghl60HZep5gL9LUOfS8JKn6u0D9KlC/MtKN"
    b"peon1GWROtibug0TqdcrsWmfwu0mg+ernPCD86pAidoM6tv1nWTCEPeBETIkNJFWq4ZArVa1WoWrHKTE7vCj875SbdqzFFa4Sykeo0InXyhq95iV"
    b"CCXjD4ZyCApxvxkpwnh3QUYs/VZdgXatZrU6Vy2ISfsZBegHeaTqqcTVM5JHRp4/5BGOPf477aMM0HcjQgURhBCLQd4FeDSC6t8m4AWdZD2mPGLW"
    b"C8e8VrYa5koQZUfYJ0/YDPYKNAR0xIjlN0DBHPrcvjAWHFXwLyaoS6uyQLFWvlqWKxMkDXOkkSCov5tuhT7cBnVCfRhrtiDUH/A9XT/+xqsetj1C"
    b"C4EW4hJEvj1lO6xXgR5DnRix7L4DIW36/HPAX97RcVwki45TNqwCNqz8sw3j8Y/tmDcpPIT2AplwOsWcWPDzQrsDewP/qgf+VQ/GUo+lJVAQpitD"
    b"OvQDlA22KLQMUf8158AaLo8q2wOQlUehSP6r829DHq0CKv84wAEFFIpkhV/4IVFblsHxL3Redf6f5x0Jx4/yKf4KRqFe4I9hDunBHNKDOaS3HuaZ"
    b"gSIygHhl4K2FDGw0kcEbal7p9YL8hBlSaVUSKNTKVctwpYOkSAYb+3omFKrXB/qdsPrlcRyECH1FiLuaSH+PdqumQL2WWd2FqxKkzCa6KaFuNj1Q"
    b"N0IX/TgjoExhnb1+WSb+e5cwLpI//r2fwZBGUuCfGUEEl8BzHvwtFVe6QFyBeAPt1FwPfoJa45CEAgMprIfxxwh28Cv/1XwBoRcXOvmvX+Tp+jtC"
    b"1r//eZ5wOL7xL/KchuNXOueRiC2Mi9AvmKaLbB98FqwxDGHMDGHMDKGPDQl1YazWM8OxWg1iNRNpx3bEatx/dh22T+oJfQ/4HfCPWBeRj7NvgDUj"
    b"kIeoLjMFZBbmhcxsPJEZMRbpCLS4mnic+soh/fg2GN+3SJ9oRUr0GoArJ2qjIlKN7Wij2Q3wmU0wV+hy9SwVUNewU6irzUnUlahCXQSgJV2GQEa0"
    b"7lGE8VOA8QPek0mtwzrpTK2nmEilHmKaHKwNwFer6SgiHVhP6EC6TqxGq5pAtValmtIDz71JdxHqcg/GhdZjNfC5neRfjc8JOH7zXqeYKow3qhBv"
    b"uiD1PRBvlBlIOVbml3Y06CFCeUDLROXjc3Gc2iNssXgt2gh5Fj1CKEvU77gdsMbUWc9shZy1itV07BbOYZi7EL/1vGn/EgtzWOgPYT0H9m4I9m7o"
    b"2eEP9foqwBhx0I8ziuprUko0lr4wlhMhn7d4LNMZonGA+QN1aUJdwjWbcByUxGNMyEohWVgrysL6iFAgkEI2tFMT1qphHWMnamfgF4Q2A1WJ2imM"
    b"oXId1xPOeH1HIHlnuqwQUR4VpBgLeURrP4hnwnXYL2LwRTjvDlCjqA6hLh3rZ+p6RRF8Jqx3QT8tT7VW0bnPlAnEgrWKaK7p9VMZYBwPPjFMQzge"
    b"GtZd9ii2ygtka6WrRX3oK15nq0GfMJFqPcTyfioTfjjP6w/Ow20N+bXd/QZrMQ1NAr0WtwP6856kZ4RzDeTBb3dBBp46rVoCjVq1alWxXfXWJdBU"
    b"IKVIuj3WSjCXu4OP1f8xtrPx37QJ1H6JEH/f3VufWpfq9VOA2JDOMLBJYxgQKxmU5VJtcNSEMq2UkLH3JoaxTQbDmEhjdHgdKk+QpmicFMTXd8Lv"
    b"tJtAP3cjUHeRbsYySIVYiWQF0rWMaupcJiwWupkrIvO2pcgkfhms/5YjpncqkrdZgQRw7uDuBCJNqHVdZ5lQkkFKYVJICexSiYvXImBb2bTOYrtT"
    b"pGyqCwN1YSnC+lIW1pZysLaUxWvbIKE9qtNz0bsLjKMK0vHs8ClC+8R2KrwGVIBrQFhzeSpz1UBpJrQV86K2vnYh0DegwZEdf4HG6z2YP60KAno0"
    b"4SpEOCdFdpH9a7t4MZpA1h6d7EIRrk05DGH7CLiWl18vTer1hDU6B2IfXJ9B+VzZIBlSmra7alEcUIc5pAR9BNdrcifo62U857E9wbrIIAzblRwy"
    b"YGmyFTqvVTvpcm8SgZ4AeUVSKIy/sUSQGLFvyGZwiSB8rSWN5NaDzXLp9BA6XUEG+hH0w7NaQMspnWRlOaScLU/KsYWWKmC0IqoeVqd6sJ/iyCNl"
    b"QgOJziQMlJEB9IEG0RUpk0psRa5CEFh7LS5BeC3BUYd1TC+kQAp9a7UwHY81nKMK53SukcqvCPl1fsyPdQ3ppKuaAlIjPJAiqcDuyIX7G9rrTLcX"
    b"8yc69Ykn3SfdVFA3qEMvUQnK0P25DCbY1AnJltD94yzRP8K2K0Hb9X5uOy4n5RfldJGD6/lRSI7sVI6SLFJidaQI9WXR+uJynH9RjiL44z2ypAxb"
    b"1CsI2dCblJmbMn75HKYjpHMkjjHpZ187P3eJny9yG/7zPa/qX+SLd/45n0iPil/oga+zaiH9V7p0fgZWsp7c4X9cj67Zr9tLmv26Dt3BP5evvBP9"
    b"//pL7vx90r/7Y2Xf6bel73+98osBJvVTG75/79hTTr7zEAj/66zff0fXv/dj/uGP3tnkD3/o3+IXHBIaFj51GidiemTUjOgY7szYuPiEWbMT59Cf"
    b"VKfegxnp5j5qtMeYsePY4z29vCf4TPSd5If+rX//1+3i38tM8FcWOsu5EGCCUuakiPbPzKc3FsyiN8BbtEvwRfjs9YLkL9RzgQgdz2nK+aPBXfSN"
    b"fr2Axv3/YH4nGg9A/svZD7L10cPsluzJf1z+giwhNx6uy8c3TWkyQYFN05tYP+e/0nhb8BEhqwXUmWTGj/uBEn/ybfI/+3EGMv70uc1/9XHJH8/u"
    b"1/krNtH7s2XS+0ytIv5WueKfLVV+Ncn4Yf/XX9rgP8kzMEz+3hj+nXIZ/80ylOlIz9ryY/8mZCL0rVOMt7On+o835n8GF9K/IXS5uWP+a2iJOvbU"
    b"/P/5R/zFjyHxk6J/ovO/0R/M/yOfMe/z35s/oryZ3B/Psxzm5BMSHBYYjB8ScIyLD3N0/MN84aIHAv4in7C82NjgOYHR4bMDo8Kjp8VzRKf8UX7J"
    b"sn+VL34ONzwwInpqDF1359/CSHp/YRo305hDYzmNh2k8S+OVyB/rYUXR+6hG/Rf9U6cLOPxuRVs3hhDV1RD6AjzGa0DS3RnoOuABdcgKPMYIDYQM"
    b"gcdoqwnXi8Bj/KgF8xV4jJt14BoQeIxD4ALJH3iML4DCgMcYp49QFPAYpSDgJgOPUbM7VT5+PnytKULbgcfYsxdC+4DHz4svNUfod+Dxs+QevSnd"
    b"MH4DegC8ah/Q3QLaBTzGGUDKPRjC90S+WVD64PdFPgHp9mCI3xvBeTwBL1pSeWoBT5MImUI6RiNriA3AYwwZAOcAj1HRFmIQ8BgP2YHdA4/RahDY"
    b"EvAYW4EqgGcMRmjQYKp8jFNoHuNboFOQpw2w5xBKH4zbh1D93AAoO5RKxzh3KJV/D+AToGR1BmoFHOJA5cG4FagB+O2ALsMQEgCPEb+b1w48fh9v"
    b"sBP1/hJ+M+d3TMBjHOBM8XbO1LU65jHm0zx+x0YdglsDfp4dcMlwKh1fbwtoHiP+HIEAP4PpQr2Tg3mMo12oPB6AIa5w7Q58GOADIAvcFkDHEVS7"
    b"MM4ciVAq8Ph9nqNAlcBXA05xo3QIAvwIVAPpXwAz3BFqBB5j91FQLvCmgJdG0foDho6myg8DHDIWbAZ4jC1ATA2wn3HQV+OoPCRgDZAhpGMk2FQ6"
    b"vm9nzqbKxBhCp4cBrqHT0wENxlO8IeA8IBcoB+O68VT+DMAamsfYTvMYlT0pHqMNzWN0p3l/wFwvhHyhTIwCL6pPMBp6UzzGmglgq5CnFXCzD4wZ"
    b"8PheYbkv9BfwFb74niHYKvB8WHIq+lN6KgPa+tP2ALjdn+p/jFEBUC7kwRgzBeoGnguYFUiVWQJ4O5DSUwD4PYjKYxoM/RMCfQ58OmB2CJUnF/BI"
    b"CFUXxkt0ei1gC52OsXsoxZsCzg6l2oifX/iGn9nQZAifrzoGZAp8NaBaOPgo4DUB8VOPYcDjd8KagZYAj5/veBpOzyNA46lU+S6ARVOp8ksA7adB"
    b"/0D+IYDB06g8YYBpNF8JKJhGtxfwI81/AVTm0OPIwX/vpniMJM1jHCXiIxDyiqB40TtqmMfvqL2IoOoSvaeGeYzbplN5KgFf0Hwr3pA6kuIxatI8"
    b"RlOaxxgSSbUxKhLHJIRuQRtrAYdFQVwA3hEQf9FCaNuAm6KoejMBA2aAL9WCOQjYNxp0At4CMAwoCHiMT2Ogn4F/DujOpec+oFos+ElIH4KfNQTa"
    b"B3wyIC8OoVrgMd4EagH+AWCveOhHbZhrgNviKZ23Ax6Ip9sOWE/zDYBaCTAHIL8u4CSa9weMnAXzFvgowNJZVHoF4IdZVJnKs8E+Eyn7TwfMAXKE"
    b"PLmAKnMgxgHPBGybQ+mJcVASVe8QwBlzIUbgMgFHz6PmiwfgFyAOpHd+zgWjL1Ay8BinAWUAzwV8NJ86twUwZSnMc0jnAZ4HqgZefgVCv62gynRc"
    b"CTrj9xWBx+8t3gRqxLYNeJfm8XuMr2neYhWUuYrSeQngBZr/HfAlzbcCKqym7RbwwmpKn98B1dZQ44jfixy2hsrjBlhGp1cAXqfTHwAap1F9awLo"
    b"nkbl8QZ0Wkv5HBdA9XS4PtAB+wQ8BWQCvMt6hM6sp/L7Z0CfbIQ5A+ktgAs2UWOE38ucDtcQ8yA9CjBuG+gJPH5XsxZvsq3LEN6rddtJlYPxAs3/"
    b"DvhlJ6Ubxie7IC5D/ueA8TzaVwOeBUqE9BpAmWy8sQ1D+HcgrxzKBrwBPfOgXkj3BpxQAH4ceF9AXT74Hz2GEG8AhQF/C1CjGOY28JqA/FIg4DHO"
    b"2gPjC3wi4JyDMKbAzwMcgzd81mcgNuDRQ1Au8NWA6w5T6RmAqVUQJ4DHeL8K/62QIfzbEnGM9jmADkBBkO4IuOsY1Q88wEc03wJoXE2PL+BwoHhc"
    b"L+A6Oj0DsLGajlOAnOOUbWD0PgFjAfkx7j5B9e0+QOWT1LkYa05Rcx+/P6t7mq4LcCLN4/dpS05T5eN3aj/SPH63tvsZ2ncBfjhD1dsOuPUsde52"
    b"wLAaKh1jXg2Vzgeceo5Kx+/npmMCPTF+OEfp2Q54+jzoBuk1gEcvwFjjfgb8DsQHHv2OkCvQ78C7ARYAtQLPB3wIpGnAEL772/cijDvwwneAL1Ll"
    b"Ywy4BHMe0oMAOZcpW8LvCG+8TMdB+l1hYdsv402N6LEDbK6HsYBzBYABV8BX4HIA26/Q+gNWNECchnSMxtdhLgFvAih3A3w78PKA15rgHOAbATVv"
    b"Uv2AkX+T6h+ML29SZbYCdrlF+UAm4MRblD6+gHubwX8aQrwGTL0NayngMb4BYgPfBuh4hyoT402gIEj/AthHAGsI4C0A8+5Bu4DnA7YC7QPe/z4s"
    b"0R+AnQFPAh55QM1HjHoPIS5AuiFgJVAr8Bi3PIL2dGUI37O+85jqW/y+9eAWyga4gLtongdY3UL3M6CA5jH2ekLnB1xP8xmACk8pXhNwwnNoL9Tl"
    b"C1j3goopDYCBr2AOQHoQ4INWaCPwGK3aoI+A9wZMeAd9DXwi4Lr3MEbA8wENPkB7gTcE3P2Baq9LO9j8R2gvpJsCsj5R5dsAmn2GOAS8OeCkz7Sf"
    b"BFxD8+mAp2m+BvArzeN3zx2+UP3vCFgG9AXKqQA0/ArrAyOGEJO+Uvnxc0hnv1L2UAuo9Y1K1wWcQvNBgPk0zwf8+I32q4AB3ykbCAIshyt+PPdF"
    b"776TUBdGP5rH78Ivo3n8Tvx1msfPOAYwCOGYBgF+AbKDdIyqUoRw7PD78/eAHCH9AeB4aQK5Ae8NeBrIG/gawC9Awn6QIdAaoCBIPwIYKEsI/flz"
    b"wAw5qkyMigqEcCz8ATcA4fmSAchQJFAYnCsNGAEkXEcB3lWkzn0AuFOJEK4beYCuylQ5boCZQKlwLkZHFZBxewGNVQl0CngTwANAz4GvBHyiDnoD"
    b"j78NIKdBlS8PuAXI1Bj8HmAvTQJZAG8OOE6TysMG9NEhEBvSfQETdAnEAT4R8IUhtBP4VsA3XQlUA3wboIoxxTMBk00I1AI8RlY3AimbgO0BzupG"
    b"9WEi4PVuVF2dn/XAWGsG/Q88xpdAUcC3At7pSQjtQQDI70OgeZCOcURfAq0Gng34AGg78Bi7WlDlmwButaD6eTtgj36EMNaYAlpaQlmQnwTcbkmN"
    b"Ecbc/tD/kI7xWn/qXPxtBTUbQrgWwt9YcLKjePythQ+DKB5/c6FgKMXzAU2GEcI5jr/DcBuoGspEjgQqBMJ+rwTwFRD2ya2A652hDyFPBuBlIAHu"
    b"B8BxwykbZgO2AGH/hnGNC8iQJx1Q0ZVA7cDj7z2QQBwcrwG7jqB1BnQcQaXj70D0G0mnAyq4g67dIM4CTnGn9AkCNBpFCP0M/mbEkFFUf2JUGE2N"
    b"hTLgRaAhcG4t4EgPsFXg8fclDDyhLuDtAHcAxQPPA/Tzos71B1zsDWMB6fhbFGgCjAHwGDcB5eL8gNVAOI7g71QIgCog3cQHbNOHtlXA2UD4XkEi"
    b"TpsE5UMejDsmUfbGAzT0Ax7SMfbzo84lAcf5UXnwNzDCgRLx+hBwGc6Dr3Ppb2LU4GtDQLcpVL+JvpGB+xPjizAqHb+Ig9+JKYEyMeJ3WkyhLoxj"
    b"aR5jCM1jxO+KVAAvRKAhuF5A/J6EL5SJEb/ngHmM+N2EXOAx4mcZcTkYz9M8xg80j59fx89LmwqvHwnhs+KZYEsYg+l0jPj5bFwmRvxsNk7HiJ9T"
    b"x+kYj9LpGAU0jxE/K471x4ift8M8RvyMKM6D0YPmMYbTPMZlNI8xi+YxVtE8xkaax/ia5jHiZ+EwjxE/e4brxTiYTsfoRadjXEin3wFkRRFo32cC"
    b"jQLcQfP/+f36t1r03ZNsf/9TOzPurBHJgyc5JORv2ZwmIa+VyJ8uIStIyMoSsqpEeeoSx7UkjutKHDeQOG4kcbybxHFTCbmXhNxHQhZ9aJ9rcsXw"
    b"juqLOtHjSdz0yeqPd3IvjRDJJ31nTV7O/l4skknPKSN7yVypEMlx19nuy46fOSqS3Zp8Njm8XlotUd45kTzXb8q25UR2rUR76iSOXxXJurUOEbLN"
    b"9dfE+Wtt5+Qf2X9HJPNusczSeNd+F8msOmZ1/ukn18Xt80tc6HAjo1Ukr5yUVOUQcDVfJFfX+6zsdTWZLyEfE8mDbrPtB2auviSSC28mFi1r3U8/"
    b"fi3uj0Tix/avkTi+ViTfva3/xkE+f51I7nGF7bMp6uwGkTzaX9PFoaExQyR/qk36uitjZZZIdm8Y0mLbr0JsX0/rHBo2bVwl2tmZe+iGzaG1hk3d"
    b"RfKo256LjRoqe0jI88X9HaDracQsWieSvRoNpw4LSF0vIbuIZEcfo0n51d9cRXJ7vY2y0YrmERLH2WJ7uWVr0vPU90CR/jWT/dqNAk4sEMl9G/2m"
    b"lP9WtUgkv5ls1GqbWloikq0bPNHOefuVJexJLPO9NK+sbSvQlbA/JQl94kTy+EmDXPPNSuPF+vn4jjXmvCoX1bd4sr+jZe1+dYny1ETyukYbz13o"
    b"tjbjR/vVYfw4v/QZP45/V5H82nfee9V4vASm5Ps++gld5nwxFsnnfY2SuxRWmYhk9gRt6aqAgt4iuamexXbgpfQVyfcmskOMs+73E8msRu8ess1P"
    b"bUTyqmZ1lZ1f2zzE5d9heuU3f+0uMf96/JE/qQzwVM1vOWkmIRtKnN9V4nxj4sfjJoRE+SKZ1aQ9tPxcg5mE3FNC7iUxv1gi+fitJI+qvFfWxI/2"
    b"YSOSnQPYtgOrixzE89HXyM7y6qUREvJEkex7y+bx5t0l/uL66v3mF+x7FyySi+v8leQ8vk8Vyb/Va14/MPRWb4n+kPS3pIQ9WUnIEyTO95E4/6VI"
    b"nnTT87jOu7TXEvnlRfpY+Q8p1ankKYjkxPr4pqqrBYri+eXvM6fL6gwlkXzihr9hwdGVyiK5W+C8lUZfs3Ul8ovH762noX7Bue9Mifko9kcGXuyy"
    b"XeZPmBJyuUR7d4vkPhNt3IyPXDslktUmDcqr4n86/Ufxo9V7wele7R8b0I/+455IXtEYP6kXWfxYovzlEuWJ1wMK13xPF2w8IfZ/dH/liGSNGw5+"
    b"DvMFVhLnsyT631okz/T2fSSX2mgg4f+NRPJWv3lyu1aU9hHJnyfp7s7nLxPbp8E1m/FyeUvGiGTdmw5vLV9ne4rkrIDY5s37VowX1VfUZHu2wP+J"
    b"p4TsIxGvJ0v0f08J/XtJyGJ77M5mh6b5fhf7+0HX5w03OnfdTSQH+zoUyy3d7yE+Xs8etHbekTHoR/82ViQ3NiUeltV6KfbfNbcXPD9waruCyD8l"
    b"+uqul004OkhCHiqSe3sO6tqr9cgwkdzHz5+z1q3ITSR7Xh90x8gp3V0ky9cx+8u9+xotklfcnrLxYMKGqaL6z9f6ve558UmKSOZM0F296fl5nrj9"
    b"vuRzuTHfckXyhcnebbbSB9Q74g9TtSx5v9jeY+t1VXSWrhXLjv6JPpbvHieK7XtiImut736xP/C8afNlmN4bsX35NXkzHSa8EtvXzaYF29aWZIvt"
    b"K+tavFMZ/6SNSJ7ebHdxrWBPu4R/1GD8KHuK5Ppm9V0OV4+K52virSEJB1WOqEjEU8nxEcfT89c8l/WyuLFPWtwf+hlphS9FT4Bw65sSC5dxq5wk"
    b"ZGcJWfScGPfTlUGbD0za7yIhi+3NarL+RtWa7+4iOajRyEI7YtW4jvWd7Y7+yr+L7V3x2qAF5XWfOBLzebp4vjdreqZFbY8UyUo+iYbHar9ESeSf"
    b"IbG+jZaQxfql34mt6LLxotjeP09M8t5V99lPQlaQmI+WEvWJvt7OHd7sYFTFfyqOz7S/EK+vixuSXqQFrDomId8Q98/VWTkHas7fFK9nA9jzVHcf"
    b"viUhN0vIvST0s5fwJ8oS+vaQyK8nkpPGa1oPY54Sr5eu3BlyfuCKbeL5QNxhR+2K36YmIbMkZLG9X/AlRy9fekicf1uAeqoR57DYfq/4+811mNSx"
    b"Pqyr914o675OfH1z/kai9+bSkxYSsq9IZlzxH9N//8tQsf3Vxw8ZaN+xvjznGR+062j2KnE8rrNrsR2/bITEfBD3n4KPtvva8Gvi+TLz6pSTu9iP"
    b"SkVypr/h17Ue92skZHF8/M3LR03n1Gbx9dXKen+V5ft+txXJoX42l436Lc2UsI/f0I/x5JCEHCSSzRuSjpXlVvaRGL++4vk+ZYFr//Hb+knEC/H1"
    b"Eprir27rdL5AQj7RsZ7Wfrv5wdlYkXzYc945bb2lOiL5hKf3voHmX8Xr9eNXPE3yH9wQx6NVN2fdX+7bJu5PdV/WyV1DLoj1S769IKFnS6OBhP7i"
    b"9epoH81ey7SqxOUp1RldOliT4yoxf8Xxil+74M3BOVfF/iSudsr2Y7pF4vWt+QR28sGoi+L17YWrpFyVRaaRxHFjsT006R/Qqdzynzsu/7t+nuHx"
    b"3JioiOhwHyvhu1zYHvEnXK2pRwORHi3r0HIPWvb4g/Pxg6HSdN7Ox9Cf5Jen8//n9y/7Jf+nC/5v/ixJAmlaEYgDuAtIH/jvgK1AXCAVkK8CngFi"
    b"A90HqgBKxd8jB7rGItBloONAe4HygNYBzQeKAJoAJGsDZVoT6DXQfaCrQMeBSoG2AC217rg/PwXyugwgUCbgZaBRwPcHMgHigTwUUAboPfDJQBrA"
    b"CwAr8bfRgWQHQl22UBfQfaCrQMeBSoG2AC0FsrWDMoG6AWkAyQC9hvOagc4B7R/YoU8aHIu3J1AN4HegJOADgdhAtSDPABwA1BOoAuThgEygFuDT"
    b"gd4MItAzoGagy0DHgfYC5QFtBlox6Me/TTgMJpDpEAIlApYD9QFeFQgBJYPcFfAh4DWgIKC3QNVAmUCOQNlDCbQNaA3QQqCZQKFAE4BGAtkP/fOv"
    b"q2M/rPuTP6D2rSB/ka6A9xNBHd/tl/yZy+ArMh/kJdxTC+8R5oXc0Tg0FmS8SxneYQ3/jkq/+kZ/DQ2Zo4lKIhStV3FMkXznJFUa5/qzHSwRChPm"
    b"6byPZYjw3X0PpA3peJ+qGcKdoqLRHNAmWLgnFf79vLeYaFcrrvD/zjsBLkP9oSxR3S7C3clChTpxf9gv8FdlivYr+3l/LhOJHbpMJHbT6tgJi9rR"
    b"Dn87RrmTHj/vzWmFLIW7V7KEPWENnI2wL0bgjWZ+2hGxozckd/HqXG/Hzm4IpSNbKMcD0qcJS8D9xYV+xT0xDXFQvPA9KMk0k7/R13g/Mid6Z7OO"
    b"EuKEUjjdT7OEvYevI8cK2zWOzhlBt0vUP9F/u30LhOP84w6of2Uz/5PjO0Q4vn++A+sfjfEQpPiTvXtB7+H+7dyKn9sgsu8f6/3Hzv2fbX806i20"
    b"L7ybYbx4N8NpwrqtgWehAVCrvXDnTitIxbPdBtBGuF8ynvdTIQfec9heTHjPaHx0IJwfDHkHgmyNqKtKc8QQ2s9U+EftOxgstDxn6IMI4V6S1O6A"
    b"LkKv5SPcie5nD4SQqdB7eQstORp0j5LYR1RBukL6X7YA4EKPEnjfFiZPl2fHc+S58YJ4HB6Xl87L5PlmcbMSs5KzdLNNss2zyWy77Mqc6pzaHEFO"
    b"S05rTnsOypXPZebq5prnkrl2uY65brnsXN/coNzE3NTczFxeLj+3Ircyl5PPzU/MT8/n5VfkV+fX5gvyW/NRAbPApIAscCxgFwQVcAuSC9ILeAUV"
    b"BdUFtQWCgtYCxGfyTfgk35HP5gfxufxkfjqfx6/gV/Nr+QJ+Kx8VMgtNCslCx0J2YVAhtzC5ML2QV1hRWF1YWygobC1ERcwikyKyyLGIXRRUxC1K"
    b"Lkov4hVVFFUX1RYJilqLUDGz2KSYLHYsZhcHFXOLk4vTi3nFFcXVxbXFguLWYlTCLDEpIUscS9glQSXckuSS9BJeSUVJdUltiaCktQSVMktNSslS"
    b"x1J2aVAptzS5NL0U71zSgrsU2p8MPZDeqQ+qc2tya3MbcwW5Lbmtue25KE8+j5nXCLq0gDaOxW6ghy9owgFdEkGbVNAnEzTig06VoFUN6NUImrWA"
    b"bu2gnTzopwsamoOOdqClG+jpC5pyQNdE0DZVqC8fNK4EnWtA60bQuwU0bwfd5UF7XdDfHFpgB21wg1b4Qjs40JJEaEsqtCazlFfKL60orSytLq0p"
    b"rS1tLBWUtpS2lraXonQCZeB4U4z1xvrIgy7moIcb6MCB+lNLMqHuSqi3EepsL5GH2syhJjeohQM1pELpfCi5BkptgRLly3TLzMvsytzKfMs4ZYll"
    b"qWWZZfyyyrKassaylrL2Mvly3XLzcrtyt3Lfck55YnlqeWY5v7yyvKa8sbylvB3fJOKBhxLasS7PHOzYjecLVpzISwUr5vMqeTW8Rl4Lr50nn6Wb"
    b"ZZ5ll+WW5ZvFAdtOzcrM4mdVZtVkNWa1ZLVnyWfrgqXbZbtl+2ZzshOzU7Mzs/nZldk12Y3ZLdnt2fI5ujnmOXY5bjm+OZycxJzUnMwcfk5lTk1O"
    b"I8yJ9hx54Wywg5ngm8uh5wEfxr8Gxr4Fxl0+TzfPPM8uzy3PN4+Tl5iXmpeZx8+rzKvJa8xryWvPk8/XzTfPt8t3y/fN58CsSc3PzOfnV+bX5Dfm"
    b"t+S358sX6BaYF9gVuBX4FnAKEgtSCzIL+AWVBTUFjQUtBe0F8nxdvjnfju/G9+Vz+In8VH4mn8+v5NfwG/kt/Ha+fKFuoXmhXaFboW8hpzCxMLUw"
    b"s5BfWFlYU9hY2FLYXihfpFtkXmRXhCoIvOREQTB3k/8PzF0eWHo1WLkALByVMctMysgyxzJ2WVAZtyy5LL2MV1ZRVl1WWyYoay1D5cxyk3Ky3LGc"
    b"XR5Uzi1PLk8v55VXlFeX15YLylvLUTWBtgtfMmfyTHgk+FQ2+FQuLxl8Ko9Xwavm1fIEvFYeymJmmWSRWY5Z7Kwg8LTJWelZvKyKrOqs2ixBVmsW"
    b"ymaC3yWzHbPZ2UHZ3Ozk7PRsXnZFdnV2bbYguzUb5TBzTHLIHMccdk5QDjcnOSc9h5dTQXvoVvDOzFwT8MyO4JWDcrngk9JzkYBA+B5eLYy3AEYc"
    b"97Y89Lcu9Dhqpdb/bLCdILAevOLGr6a3gybyoAueGW6giy9okgq64D3HhH9PAGvlgKXywUrb85lgoSZgnUEFyTDqfBj3Shj5Ghj7Rhh9bIOoUB4s"
    b"QBdswBysIKgoE0a2pUgXxlPS92HP959r9H/mj433YmIwEJli7iyr0GeZ27IPKoQcg5dibg1J/RkEYaVKqsgqBC1zI8KlpBmEDCL9ZRX7yhLSRMpA"
    b"BiHNG0t6kDqdUlRJBSm4VpfOZiQj0kriXGmTMwoXNHtu2zd7SO9U6btO9yO+y6S8n1eUrt1lyvS3qnt7DuOlqCwlU2SlyBSpZzwpBsFgaFgjJPXV"
    b"1sU+TuUWA6sLEi6WVhZ/RY5cYKVEKshKTZCW1WBM8LLSINWwIK+hODE4jhMRPS0+JtqKSXbBiXIacp7hYTNiosOsjEhDnKKooSXeiNNkeEwsNyZW"
    b"uA2XlTnZEx+X0jDufDws3MQrYlo0lGrCHu5kwiKtrEgjHRWWDWnHYlnZs2xtrP1AHAAiSYtk/D9FP/q41B8cJ1OI7p07CvpfKoVQhbEmFBkpBIFW"
    b"Pu0uc4V9cXi66+OAlhv1y6+Wnug1ftR0x0w1rs6j+pg6u0UfbN81S3Gqxu2Vze1ZxOV5Zr3qeub1+KLTWfYNsisuHXDps7vuavyiNffi0flwwdct"
    b"OR4T608FHHp59J7C9kXXV53yvWFes3HW2xc7d7g2JWWu2+A3yqlo7I6GtV1sbQmZAZ7x1k0HB+Ud1yge49NNxcLp4DMLo/tj86d93Htl3sxeqhqT"
    b"V+rMsLkc/fIkQ3Bl8uzF91dmtPWwblfxyX89UXWYwaXvQ26ZaYRwrM8SEfdVrpxZdJG3bfty9tSba89GcI+2HOjnvTSlm175tm72PNfamNbF0Zfm"
    b"uQSbHHF7+7HlxYbLfqfvn3VlgKESOSlECvTIAtIY+rKrmbQuqS22ZkUpLVl54GVk5KSkyK44QxdpbWnNSvc1dUWFU+VkDWo+G9UVKtw5Vv6S9MaH"
    b"1aTHkKNz3cmRVv3IvnhwlDRMOwbHPTY8Kjg6zGQcN5waojgTj4gZEfHhYVbapCbOLqOhwrImWVYD+w4gWQNZdpRWPbBWyZpu0WEP2TJXUop0Bg7s"
    b"vn8G/3wCYyNVrTGulnTnjeS5LhvOiY/nDurff/bs2ZYzxBvMhsbM6M+NjIjhxvUPjY3qDzqBJYMdgwljCw7E//UjB/Yj7SzhOBksajdBSE8gvcjx"
    b"IplkLHP9ywrCY+Pj/qKKeFIZK65BEN+lGSSSmNBSKQwCWc5MNs4rfsCvbzO0+D1yg+y6AXvmzXNKf+0eyaqsO/L67qsDd0YZBT6YfON6yepZ06fE"
    b"LZw97Cr3o/Edf6tbzZMalAeFskzI8UTRmOYn36fvtemzU3rj9U1XtMZkDfHw3of6PO5qaBxUt2KpzU4j13dqX4bWPNmWd2xCP92CJV8nzrS7EHl1"
    b"5qLGsRHdTnmv6oK0h5E1RzIKyupeHnpPRjhUuy8fZO++5Tb5Ulr39rZ7I69oqjv1uJN2mmiy3e8ecThWMMpfgcF7Fq6jabZPT+/l4MFP+YE7t1un"
    b"fYvbOndC7sgXc+7Pi3eYnrfdfW3l8S9Baas3a7UaVNYpFyps5jeWjQ32fZWiOmXo9yyntPoxDy9fHHrqwPoLpWq39l6KUWE+Le1aPnGE+TDzOkbi"
    b"s2F2iQ8zTTKkQgWjjC+f1Jh6fucHm7KErfYfzsWc2PP5i19IfsMLs8gvOcP5rw95Xzc85Xjw3O1+pTNLj+3+ohWjHRDR8uB16ryIkfGFLs+7Biop"
    b"MtxHWO9S1PNrYBa/iBiwOT9CZ1rfxUUHBr9q4/zmkDh684q4uU1qxxQusoYkna/pzzv4xmw7Kd22cNZRbf2HLlcyA85a+z1PH+XVNl0mJHxa6MJ7"
    b"PI6u8dWxYYtbFgZvv7z1pdFdxSSFN+uVRpcX6oTfPfCsMHvEDPbpj/Uyij1Zg9q479RCK4adiUy4fJvtamRqo9P9GJkil0SmyIRQYUAxuEt6vTBm"
    b"SUl6/0Wp/xT3yiJJyr327jjuGRMDmcC+I6ZGhAbHh5s4JcRzYmIj4ueIAwH8PxD7/gH2pD0OBLZC0YrE4r88UKUwfg4JDBwSGBASYM4Vt36KZRpa"
    b"ljZGF6Uwx9gcenPAt9suZ4M+kU/82EWVsnb60u6HFp5UNmoeGHlGvVGp1e7EFtmKGvurhKaV85UVKnPCli/ICDKNKt/pvv0JZ0r9nW1eexQtTpbf"
    b"KOxblqRQfn3TpPNB+jJPps5qYXn2VO//uFiefXmvy8GAxlOWUgnFnLcXZrwd5J+l3TbikMAurCQ6bEBiPi9Utd8Vxw3t92/LqVz1n5Pn3vuxShVP"
    b"Y3ZVxtBXn+/39WMaj/Exz06KFagPOug+pfHFi+HrFt+Yu2fuMoMbDrtXB7SsGLdE/01W/0kP0gf3K7P2PX3Q4Rvryl6pobv3lK+3W1C/I9ni3Vif"
    b"dd0GmJ20jw5b6HVou2qpXo8lF9oOSS1b8yGwtdbz2OqM5Uequ8WbBeqaH/i9l7mdWab9KNvL83avLzPsUVA49Xmw8fS75u47AlPvmQVc6TbawfPU"
    b"/onDTKVa65Im97/a4z43QHX8iNl729HdIyWMlMCb1Vp7jxo0TBj92D5L9UkP9yO6lS7zXB8cPxmbJIh9bHrn2Igtp1+dMJx4c/Ga52PcyYLitDvP"
    b"J+8q/9JcMfXe8c2L5r649mL0Y/feBRrm+QXzpyU/WhmSGLin/5LrE7f7H5ttbv76xYyT5mst1joOHHf87lKXFacUPE435A3vH7/xQ3R7oomvhUZA"
    b"0MatDuOslzRVpOrc3jm2bVPFkRG8qMx6wbXU1UqikPgCQuITkimrQEdCLUIaZiHqFAN/GYz0xCdoMqSVjRSRF0pAIWg4ciKV8Jmq0riYZaSq2PfL"
    b"kFIAP4S52H6DGFbpw3/TlBl792nBWau6HitsSD8qzEEkIsfxxvBGL3OnoxBEq5+jkDDGcWNjwhJCqUgE8xZmLUxWcSQKJK0DWSxhsJvSKdh5kmxy"
    b"bKdg5/xnwa4j0v1J+fHkol1YeRPpRZvJRRnkonXiTrKUIhctJoeJqmMQ2tZ/FVvDYkLjoGURM4Jj54Ry4yw58TNIR3EBDNLGiGXStdNN+EDhTfQo"
    b"4Q3MOSDhW6fBwhv9M4Q3weORpUnXX0XfaW+W5WUKvOfoW15pjJ/WfZvSJrW7oeu3OG+aXz9HOf14eKClhUP7ydi6GYu/VQ1rUTw/+NjIwpy3ETdD"
    b"j3UfkLc5IHxJ+vxVI9gTGpXXz6vXH234dojzKs/aiq+R9x3kLHtvezTUIK9hf9fZGfb3noSdcxmamNTjrcb8/PT4xWvaLvRkjOhzYiXzcG6hjPK2"
    b"F5xPHMuNvD7D+kT6uocaK0RE+2VuerC4rXrt2xF9b38ZXHt0wKtos7KH5b1e1Da/7VK+xXxz5pguQ5XeyK+4ZnySpXuv9XS/S5N37nO3VzyjeOJM"
    b"adnDPTduaqWOd/W1Y83spb9wd1uv9tsWg0wiMvdMWsGJjik4GH/SUUY2n+hj7pAyTGPMVKXqvWPe3V270DBGa75rwayHjn3Cc04GeIYsO9k11Hbz"
    b"sjtNb9vfaGdt7XX3Yt7m2pcBoU73J8ttX+4gO1u2TnZ3grFmVXDw/tZbZwykq+44ne1i/vJ2eP/nm99n+W9qRNeyRhyd9HZznsJoN+aWZONa1Pv0"
    b"7m15w1xnGw04U5+dvSspqfsnt43GxZ9H9kh+t7P9WOTB0ZvvPUtI1H/+dOCWObqjv1/b24OT8Kj805dVz5SSn0YMLv9CvpD2SLtzJ2FG6LqhdTt8"
    b"xo47ljyxe1aiGqtb0isnxd3DPvN/zw04npW6beJMn7FurtXO57bNmqyY7Bb5dc6u40dnzJh+zjNOQyWJfdEqRZ8kU/Qt4BKQXLTxXx24/vAqsNPF"
    b"JW9RA3ZAtCErSFkpd75QBU06JCWrLmTno1pk/44Tpa26S5sM2qdg+ZsK0Xz76uATXTYUrm7VM395bfPd5reZd8gZSNOV5HQ6XdnKj/Tl2SXb/sXf"
    b"QCT/0mQC/tEFjc4yTNbH8z7uVxPfRCJeS6cQaLBxSsu3iwNDPzXFl5Aq3RStn22ZaHx4oc6qpQudtj1OLg+v+5CU7BY9aoNV9+bb+18xz6/yfhDb"
    b"eH6jxZPsqh4lE5lmLx3IJyRZ/iE9KVJtTXn4nsaps57rDZ75XjPtqt1Myy3KqceXunU3OhB8DdU8G3PjkXK84xsvjyYHjds317kOXbi897MsuzcN"
    b"6p+r5ld235GR5pa137pi9GmfnE0cfe9PN5WN340evN+6p+zCXtanDwf0O5ox7stXu24T2bVHXztr9p1n4NttZY6pYqHSaPk7cZulfOfHTJjestV3"
    b"ka6fT/6wD1frFD1Unt1+nto13OnG3JGJJbNtLKy3Xql99Pb9y5rj/Wreaky4kJWik0Gm6KSLh0BKirBK0UmGtHk/3MXQmQFJEQxC6ue7GCmEp6yS"
    b"aMiZhDQvhXCCvh0KB+zB5umil0xSlCJ+cRuDOP02obBu76JUlwRuc9eVhwPuXS58nsBJjzq0JRY1L89nyE7Tn7W5ZY2uBotk2VjByou0G2DLsrVk"
    b"2Q/0I6WTGUQbb1Fd7qJL5KIL/5SZZUb2oC4/DTuOO80Ij4VVa6fLT6tepBmVzSjaixMRHhVm4u3lZeLqNXaQk731gH6ktSvZz8XeZqCoPKnO5eH9"
    b"JPt5xQfP4Jp4hcfOiggN56WoPYVluwks2+U77t4QT1RnkgsCXqvjvw+DJLl+n/dP6YGepCmlcddfakx7FlJ478YaFvu2VnY2A1i21L0ba3IALf57"
    b"DdBfXgCUbF1t5aQVVLCkPm7OlciSYvRm2kTe4IhNvcapvjnbbNlgs/ztjVfzpeJiXgZmqh/JX/f5if2KS1YN3BU73qY5ftt2I3TDkSEm0c+nV53d"
    b"ePvpFvbB1dwJroaOS16v99pyVe/ovJ3Tltf0OvXcb66Vh/WaKOW0C6z1FSa5yse5t/anlCuZsp4OP7Db8/izCJm3zVuOn+mdunTmrX3vLD54HPQ0"
    b"Gr1gVOgGq/PeAWMsTzVsNdw8X2VRdYjZpwKrs/se3u2eu0pjcHLNru9X9n0df3bn1YDPJwaf9FQ0Djjze/lOFbPxPg6HDh0zOKWmvTjv+6EuPVwC"
    b"X8s73DbMjOz2vMetfkeszuwY2mZbNeCszZOTIYPCp6Yu+aJ8OP3VLCfZi1NeBQ99EXPTq6rnwPwLeVcdhn9YOIx4O7qw8Kr8tnH3Ldq80z31ArOe"
    b"5ftHOI89s6m+O6sn597p6yfHpk17tws1Hajm/JawWbPs1MN+Wv0M+WN5J07NrNwy41Fug3nu5YarIdPSLmg7T175+tE3kpW3oW7YEoFvn4sr5z+w"
    b"M4xutj9RVX1ya+a01ipnoxc3WJvtj8gINB37K52pYJ538zTuvzRCdbayQqDTSjJocJxe0pJnUslj7i3tMd/y3YqZKkOqKyvOXzl6a8cVrXv5i5uf"
    b"bZYq8bbpY7340L1l3Ro4lwYypn5lRq7bPObA5x6tsZP2rL9gemdE5Ygdr96JLgDcwQ+6dlrur1tgveK0/Kwelaltfs++ral5Ifd87A+r9l0FWgFo"
    b"SkjA4raH9eEFBl4D9J7EkoHUqt2X9CG9eZ489rKx/+DNKeqAGYvsMGEQYM7C/3jWmlv1Fi7dozot3YPIKaR/p6U7+x++T/WP1SZ5y0pbeMMQS8qk"
    b"ovg+obzQE3RVxelwsSOX/KvFtc/uPgvKIq00Dx5qIIbWFhTciBM4xg5fYakeVRlz8V2ocusj+waXV9vSs7W7aZ4dUR27zSfkfP34qw2KcV9md5+6"
    b"kpWU3D89Xt8o5G61Wm4OrCt09CPcz9osVW87fLv/GNUT09SVK1XqAk+fH7PPed1J9Sdkb2PT+TyXwIvV59usN36/ybPm+GaZ5NVa9D+1V2nAaUtu"
    b"y2VyhX6p2mVpk0THyNaxijelbSfFDgvbPmn09x23JnINFvWV9n/rabptYsTBMydVm8+nuLBf9GIf/LLlvn911s6YyRbku+PZcz0+zTm+PKb2yfyP"
    b"OfEH2VMHkzmt9kV9HpKX0Mp3di9Ors9Yk3PIeSDP2L458POk0rSvN67XEUkf46efX7/NwiTpUNn+NMHH0bceVN2tWfUtsPe2pypmCcsCUkY/WLDK"
    b"NnaP/0aXk19do146GAzLuPva9czF9a89+pdoN848zW57tXSTw2sPuVSPbXL5tf1dRqXEvWo8a+fWx3HIa1XmkvUZXa7tnV4/8sWGHaucT/SV7+P4"
    b"Uu6t5xZdm1Xr62IG6Aa/TndMmvMuL+Y3tlrm5eDCRb9P8M99p/hQd9b4ujaHNaW+IwobR4ztcmnxh4VvFpsNmdGY9nTpmV4h3c+jkzGrl6yJm7Kn"
    b"++PipJ7Ocx/sPKrzJGz5jT2mW8dsMBqw2yTBvzTHjNPnxSSnyq9OvyXeuM1nbWt6d+Kr8n6IkTMhRk7qiJFI6/TjyJ2Mbe7UI/Ja/2vvcVEB04q0"
    b"tyat7Fgs1gAImNYkJVpj8V8czv8qwD24m+/xeF9sN6U52Reum8452uVqypWvL7fLydUXRo1NqDk/YOJ7YmHUKMG9o7856ARZf/cfd3bqh41eM/3u"
    b"LRjl963SdtrSET2U96/RuDybVc3UbQmaP91zscvB/LQRkXKab0/PereMfeu4S81M//FWA3mKdtFrXlxXbezpNc8+mJF0quhrbER51+KS9xBreoY1"
    b"ZQ4+pD/XujR58oLVTMMdnt8OtISY3Zquejmg7Vua1+Vrz5f6jHnVfGRN7v11a/fYW4zf/oQboXLeth83zapmgPnR+/uWm54UnFu7YL/32lufZCZk"
    b"zuAM3jri6IvcsqTeA0suPFvs+nhE9HnW1eplpP84i3shey7+dm9N6oNNJcSow1UzC3UmTwu63b5+nVHXoV9NLsfNd9o6IuHiqUCbZvUV177mmcxf"
    b"8OXGTtc7B2L735wfmHzoZtEC2+e2Hu/7RvPVx7cck5HKqYvLHzMwPsPQJkW1lfnm4EjdFwUtW+YN87hZPuXE26uNcUOHjz1ube+RxjjizLFkPl0y"
    b"fsS9uqPTdf2Cibjz07KnXDefxbhnrRt7vcCk9cQndcXroTHK52zDVk3m5S/uFhBIxq/LyGj8jf1RaUXwW1vZAbpLRt68ZVD3dU+D4enI9/6e4wPU"
    b"b5odKmfLJEWdVusa+2rNR89TS3U2VA/Ruqk/8Ky8lu6wxGLXA++Mlk9pWrtTOzbiTNncgwcdpt+zLBUFuGYIcDdI9c53uGSEx2AdJU5j4NDXp8Dz"
    b"W9iprVUp64aMGND7MvN7f+mXnSLjLwOfP3XHh/rTiTJdnMfi+XAx7fT3bvi44Bs+nuHcmLiI+JjYOcIbPhrUn6p+DDv/I/ferr73ubC2Jds/hFM3"
    b"NCN98vVLW3VPkT5UFB9HjiFH89x5I8V/Afqb997wfTGyH2nbj2UtDN5+nYI3/jPyqE7B2+Fv3nf7sez4XwXdHRPmf+lTetfCeBphZTr57s7Y0V8K"
    b"Y576ax5wGDsyLHG37IbNQ62s99tfPzHTdlhTWNS82gT7GYdVrR6cWPs5qi4rQ7f7yydTpw3yGtOceeiAUWKjreX2whQfJFUhU7WiJUJwSOHl3DvT"
    b"Y6p6X4huHOaWQNzQvT0jRfndjB7eDxK9Ekwn/ta8623a0DNvOXfC3+f6FH3YeMB8Qq9a06OOvGN6B9TV1QKG9hI4brIr+fCx94qTR3QqvJc67/2i"
    b"vHOV3orHrUrTF51YpOes55mw0vZE15PBcZYWkXOjh1koJGo+WbencPId95x45SPP1yXXD300ymHq4HGHl31i6d/Y1Lb2/Tri/aUz8V/fe8TGMIsT"
    b"yNM2FUmN7G+Kvs2OQ856z9gRGu9msXvsyH7HNaVnHgv7aFoVN+N8msLRvcREd++wG3HXFxpNdiHS/PTWRarsyjW/NU3P3PSQ3eit0Z+7eUdOd1Ub"
    b"Wfj6YFlNy4op43bU13rM2j/RW2F3BOGyYF5WcFTcN8XDz52mDo34euG4k/uCBRuqLrQPfnBQ69i+Sw55VuOXHDnGOJ6SPVenq9aKNdxvj/fXmuuv"
    b"UFpr23TI4+O274pPbNpNB0zrK1CpfLR6y7W73Z+29nIeapbxKD5+8vS6nQ4vFvCsrOcfufBk7jE7rktd+uua4kErB8mHLLzBDfUas+Zlyow8Gebx"
    b"mbLTmfu6TrD23ZvFnfomK0VqDISBAcI7Wh+z/g0vv7N7KELb5GRl+naRYuhLaaHiiOXvTtnblpxr+OrJaQxeeW0e5zVv0WJyUXLugn9xnP5xgjJk"
    b"0NOmfWvJ7rqq4hsmNizbAQP8xAlWdAIZTw7quDsjTVhZkH1IRboA/DcKObz/LKP7IJrRCKaO3pJVxUdtO53LwDcgxTcC8b0eBk+RlMenScllmWSJ"
    b"eGIZ7yeHQhCo98KLUUV6yNTNe+f+qasCV/SdFF2gd3Xc0GFHmnvv3jt4qWX+XF9/Q6O6mRF3pbbvXp8x33LxqM8XHgVEr+vXf5g5r7Li/eRPk5zV"
    b"exxY6r29YYdqxEHDVqXz48daL427dSPqvmPOwIbXB9SvjyQvLZ40MU3dtk11eJ/Vd2/JLlRAMpZni5ZpWNwP0WzjPJ9dyZl1e+K6NznP5lnEBO3+"
    b"YHf0w3r/hS7O3a1cxt+Yu76OYVVjYdi+rHae4RLpz423z0qPsFzfIKhI73c5R97kNsvqhbbVXofpZyPLTy17KPPbhyaFwwZ5GnfPbAq6wb+p/M0j"
    b"asXkPO3bNl5q2+xHcI9vMHZmWB9bvGjBWHOBVYq0CpkirSCcUBv+tfb0hzeaOt8gTiFGkfqd7xCr/HAL8KebwDdO7zHeXfA97VRfvr8j2+fwuNPd"
    b"kgx9DLJ0+1elb1H0zSEXfepUAKO/1aKn5KLH5KIH5KKj0ia56esTN0cM7LnW+7xT8IKz4XZlZpySoC/jFHgT9s4vOmVGLsr8XzARf91x0PhtY/s+"
    b"bh54vrWXpdHlyW3v83tb1vtMv2l6N2SXQSnzs62TxIyQTmEg46O71hebeVYs73O/39FBm8JtHvm0e3u516SdySrf+XaVtt/jy1NnbGRq1Ez/vN2p"
    b"fWjgR9XT36696XX0oePlC96vyZvDm9z3yEzsetnxysOZPVb2G7rQ+tTqt+sMLDRO2N1zCJS9dHLzpDnM5CMpbhVGIy/u8UsyepqPekZ1DzE5Vl67"
    b"b8OWZ8NuVIRvLdt3kftwFytnjUW31ycu5e99s9F04fDjSy4PNh09R/H6429zQtUOo/51wTm5n77Z8rO8q/zmeZ35vWnxxXnVC3cN3vjt/hOzkrC2"
    b"uaf4wZEjPD/Otz9Y2TM8WPq8dxY6rcDW1I2Rv6S+7oDHMfOIgXFlztZ3qye91HqWGjY4bKL3lQk7mgPHrPN5+7XHJ08Tg1dJF0MqvpZ+H7mgwJmj"
    b"9p587VTFy7p+bvX9gHW7784tvLt+iBpbPfD4rQjfyknuqj2PXt9+bk338xcsUxeffte0d/PwYUdP/GZ7mdT9eFruYVrZytAd08+pmI9bWZk5xcJh"
    b"Of/x/UmhTmFFXfYUZzP3nXN8mMi82jx1/YJ71a5717/eri612vk9U+2wg3Ht+PeTVsZMVrE0Qy8PTOg3w+pTVH7l5KVxbKNXL33cqnWSzO2c56dV"
    b"pifFGMk2lQ4fcrvw8Eby9aWhr1QWu46zP3HkQtN2O7k7bYsSQoaMqNTRubZuR8vSz669Pii4DLEKnveMZeP/pk9vjf0KLisc2hH6f+9lV0U="
)
# END GENERATED WEBVIEW RESOURCES

# WebView2 base COM ABI, same Microsoft loader/profile and in-memory request model as the DXF journal.
LOCAL_PAGE = 'https://updater.nx.invalid/panel'
LOADER_HASH = '462b36fd1be6ca9f7563466a89e57c41ef4a4def3e0a84fa885d203aea4a3aaf'
_WV_IIDS = {
    'environment':'4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d', 'controller':'6c4819f3-c9b7-4260-8127-c9f5bde7f68c',
    'navigation':'9adbe429-f36d-432b-9ddc-f8881fbd76e3','popup':'d4c185fe-c81c-4989-97af-2d3fa7ab5651',
    'process':'79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1','message':'57213f19-00e6-49fa-8e07-898ea01ecbd2',
    'resource':'ab00b74c-15f1-4646-80e8-e76341d25d71'}
P, I, U32, S, L64 = ctypes.c_void_p, ctypes.c_int32, ctypes.c_uint32, ctypes.c_wchar_p, ctypes.c_int64
PP = ctypes.POINTER(P)

def checked(hr):
    if hr < 0:
        raise OSError('WebView2 HRESULT 0x{:08X}'.format(hr & 0xffffffff))
    return hr

def com(obj, slot, restype, types, *args):
    if not obj: raise RuntimeError('WebView2: пустой COM-интерфейс')
    address=ctypes.cast(obj,ctypes.POINTER(ctypes.POINTER(P))).contents[slot]
    return ctypes.WINFUNCTYPE(restype,P,*types)(address)(obj,*args)

def prop(obj, slot):
    value=P(); checked(com(obj,slot,I,[PP],ctypes.byref(value))); return value.value

def release(obj):
    if obj: com(obj,2,U32,[])

def addref(obj):
    if not obj: raise RuntimeError('WebView2 не предоставил интерфейс.')
    com(obj,1,U32,[]); return obj


def _shell_check(hr):
    if hr < 0:
        raise OSError('Выбор папки Windows: HRESULT 0x{:08X}'.format(hr & 0xffffffff))


def _shell_path(api, item):
    value = P()
    try:
        # IShellItem::GetDisplayName(SIGDN_FILESYSPATH)
        _shell_check(com(item, 5, I, [U32, PP], 0x80058000, ctypes.byref(value)))
        return ctypes.wstring_at(value) if value.value else ''
    finally:
        api.CoTaskMemFree(value)


@contextmanager
def _folder_dialog(api, initial):
    """Create a filesystem-only IFileOpenDialog on the WebView host's existing STA."""
    def guid(value):
        return ctypes.create_string_buffer(uuid.UUID(value).bytes_le)

    create = api.o.CoCreateInstance
    create.argtypes, create.restype = (P, P, U32, P, PP), I
    clsid = guid('dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7')
    iid = guid('d57c7288-d4ad-4768-be02-9d969532d960')
    picker, item = P(), P()
    _shell_check(create(clsid, None, 1, iid, ctypes.byref(picker)))
    try:
        options = U32()
        _shell_check(com(picker, 10, I, [ctypes.POINTER(U32)], ctypes.byref(options)))
        # PICKFOLDERS | FORCEFILESYSTEM | NOCHANGEDIR | PATHMUSTEXIST | NOTESTFILECREATE | DONTADDTORECENT
        flags = 0x20 | 0x40 | 8 | 0x800 | 0x10000 | 0x02000000
        _shell_check(com(picker, 9, I, [U32], options.value | flags))
        _shell_check(com(picker, 17, I, [S], window_title('Папка сохранения скриптов')))
        _shell_check(com(picker, 18, I, [S], 'Выбрать папку'))
        if initial:
            shell = ctypes.WinDLL('shell32')
            parse = shell.SHCreateItemFromParsingName
            parse.argtypes, parse.restype = (S, P, P, PP), I
            shell_item = guid('43826d1e-e718-42ee-bc55-a1e261c37bfe')
            if parse(initial, None, shell_item, ctypes.byref(item)) >= 0 and item.value:
                com(picker, 12, I, [P], item)  # SetFolder is a hint; allow recovery if it disappeared.
        yield picker
    finally:
        release(item)
        release(picker)


def choose_working_folder(api, parent, initial):
    with _folder_dialog(api, initial) as picker:
        hr = com(picker, 3, I, [P], parent)
        if (hr & 0xffffffff) == 0x800704c7:  # User cancelled IModalWindow::Show.
            return ''
        _shell_check(hr)
        result = P()
        _shell_check(com(picker, 20, I, [PP], ctypes.byref(result)))
        try:
            return _shell_path(api, result)
        finally:
            release(result)


class _ComCallback:
    """One real IUnknown object per handler; native references can outlive a cancelled startup."""
    def __init__(self, name, target, on_error):
        roots=getattr(sys,'_nx_updater_web_callbacks',None)
        if roots is None: roots={};sys._nx_updater_web_callbacks=roots
        self.refs=1
        ids={uuid.UUID(_WV_IIDS[name]).bytes_le,uuid.UUID('00000000-0000-0000-c000-000000000046').bytes_le}
        def query(this,iid,out):
            if not iid or not out:return -2147467261
            out[0]=None
            if ctypes.string_at(iid,16) not in ids:return -2147467262
            inc(this);out[0]=this;return 0
        def inc(this):self.refs+=1;return self.refs
        def dec(this):
            self.refs-=1
            if not self.refs: roots.pop(self.address,None)
            return self.refs
        def invoke(this,a,b):
            try: target(a,b)
            except BaseException as ex: on_error(ex)
            return 0
        self.fns=(ctypes.WINFUNCTYPE(I,P,P,PP)(query),ctypes.WINFUNCTYPE(U32,P)(inc),ctypes.WINFUNCTYPE(U32,P)(dec),
                  ctypes.WINFUNCTYPE(I,P,I if name in ('environment','controller') else P,P)(invoke))
        self.vt=(P*4)(*(ctypes.cast(f,P).value for f in self.fns))
        self.obj=P(ctypes.addressof(self.vt));self.address=ctypes.addressof(self.obj)
        roots[self.address]=self

class _Windows:
    def __init__(self):
        from ctypes import wintypes as W
        self.W=W
        self.u=ctypes.WinDLL('user32',use_last_error=True)
        self.k=ctypes.WinDLL('kernel32',use_last_error=True)
        self.o=ctypes.WinDLL('ole32',use_last_error=True)
        self.g=ctypes.WinDLL('gdi32',use_last_error=True)
        self.sh=ctypes.WinDLL('shlwapi',use_last_error=True)
        self.cb=ctypes.WINFUNCTYPE(ctypes.c_ssize_t,P,U32,ctypes.c_size_t,ctypes.c_ssize_t)
        class WC(ctypes.Structure):
            _fields_=[('style',U32),('proc',self.cb),('clsExtra',I),('wndExtra',I),('instance',P),('icon',P),
                      ('cursor',P),('background',P),('menu',S),('name',S)]
        class MSG(ctypes.Structure):
            _fields_=[('hwnd',P),('message',U32),('wParam',ctypes.c_size_t),('lParam',ctypes.c_ssize_t),
                      ('time',U32),('pt',W.POINT),('lPrivate',U32)]
        class MON(ctypes.Structure):
            _fields_=[('cbSize',U32),('rcMonitor',W.RECT),('rcWork',W.RECT),('flags',U32)]
        self.WC,self.MSG,self.MON=WC,MSG,MON
        def api(d,name,ret,*args):
            f=getattr(d,name);f.restype=ret;f.argtypes=args;setattr(self,name,f)
        u,k=self.u,self.k
        for name,ret,args in (
            ('DefWindowProcW',ctypes.c_ssize_t,(P,U32,ctypes.c_size_t,ctypes.c_ssize_t)),('GetActiveWindow',P,()),('GetForegroundWindow',P,()),
            ('GetAncestor',P,(P,U32)),('IsWindow',I,(P,)),('IsWindowEnabled',I,(P,)),('IsWindowVisible',I,(P,)),('EnableWindow',I,(P,I)),
            ('GetWindowThreadProcessId',U32,(P,ctypes.POINTER(U32))),('EnumWindows',I,(P,ctypes.c_ssize_t)),
            ('SetForegroundWindow',I,(P,)),('SetFocus',P,(P,)),('ShowWindow',I,(P,I)),('GetWindowRect',I,(P,ctypes.POINTER(W.RECT))),
            ('GetClientRect',I,(P,ctypes.POINTER(W.RECT))),('GetCursorPos',I,(ctypes.POINTER(W.POINT),)),('GetDpiForWindow',U32,(P,)),
            ('GetSystemMetrics',I,(I,)),('MonitorFromWindow',P,(P,U32)),('GetMonitorInfoW',I,(P,ctypes.POINTER(MON))),('RegisterClassW',ctypes.c_uint16,(ctypes.POINTER(WC),)),
            ('UnregisterClassW',I,(S,P)),('CreateWindowExW',P,(U32,S,S,U32,I,I,I,I,P,P,P,P)),('DestroyWindow',I,(P,)),
            ('SetWindowRgn',I,(P,P,I)),('MoveWindow',I,(P,I,I,I,I,I)),('ReleaseCapture',I,()),
            ('LoadCursorW',P,(P,P)),('SetTimer',ctypes.c_size_t,(P,ctypes.c_size_t,U32,P)),('KillTimer',I,(P,ctypes.c_size_t)),
            ('PostMessageW',I,(P,U32,ctypes.c_size_t,ctypes.c_ssize_t)),('SendMessageW',ctypes.c_ssize_t,(P,U32,ctypes.c_size_t,ctypes.c_ssize_t)),
            ('GetMessageW',I,(ctypes.POINTER(MSG),P,U32,U32)),('TranslateMessage',I,(ctypes.POINTER(MSG),)),('DispatchMessageW',ctypes.c_ssize_t,(ctypes.POINTER(MSG),)),
            ('PeekMessageW',I,(ctypes.POINTER(MSG),P,U32,U32,U32)),('PostQuitMessage',None,(I,)),('MsgWaitForMultipleObjects',U32,(U32,P,I,U32,U32)),
            ('OpenClipboard',I,(P,)),('EmptyClipboard',I,()),('SetClipboardData',P,(U32,P)),('CloseClipboard',I,())):
            api(u,name,ret,*args)
        for name,ret,args in [('GetModuleHandleW',P,(S,)),('CreateMutexW',P,(P,I,S)),('WaitForSingleObject',U32,(P,U32)),
                               ('ReleaseMutex',I,(P,)),('CloseHandle',I,(P,)),('GlobalAlloc',P,(U32,ctypes.c_size_t)),
                               ('GlobalLock',P,(P,)),('GlobalUnlock',I,(P,)),('GlobalFree',P,(P,))]:api(k,name,ret,*args)
        api(self.o,'CoInitializeEx',I,P,U32);api(self.o,'CoUninitialize',None);api(self.o,'CoTaskMemFree',None,P)
        api(self.g,'CreateRoundRectRgn',P,I,I,I,I,I,I);api(self.g,'DeleteObject',I,P)
        api(u,'UpdateWindow',I,P)
        api(u,'FillRect',I,P,ctypes.POINTER(W.RECT),P)
        api(u,'DrawTextW',I,P,S,I,ctypes.POINTER(W.RECT),U32)
        api(self.g,'CreateSolidBrush',P,U32)
        api(self.g,'SetBkMode',I,P,I)
        api(self.g,'SetTextColor',U32,P,U32)
        api(self.g,'SelectObject',P,P,P)
        api(self.g,'CreateFontW',P,I,I,I,I,I,U32,U32,U32,U32,U32,U32,U32,U32,S)
        api(self.sh,'SHCreateMemStream',P,P,U32)
        if hasattr(u,'SetThreadDpiAwarenessContext'):api(u,'SetThreadDpiAwarenessContext',P,P)

    def paint_start(self,hwnd,dc):
        # Draw only the unoccupied client area of the actual window. The
        # in-memory HTML replaces this on the first page handshake.
        rect=self.W.RECT()
        if not self.GetClientRect(hwnd,ctypes.byref(rect)):return
        scale=(self.GetDpiForWindow(hwnd) or 96)/96
        def px(v):return round(v*scale)
        def fill(box,color):
            brush=self.CreateSolidBrush(color)
            if brush:
                try:self.FillRect(dc,ctypes.byref(box),brush)
                finally:self.DeleteObject(brush)
        def label(text,box,size,weight,color,center=False):
            font=self.CreateFontW(-px(size),0,0,0,weight,0,0,0,1,0,0,5,0,'Segoe UI')
            old=self.SelectObject(dc,font) if font else None
            ink=self.SetTextColor(dc,color)
            mode=self.SetBkMode(dc,1)
            try:self.DrawTextW(dc,text,-1,ctypes.byref(box),0x8824 | int(center))
            finally:
                self.SetBkMode(dc,mode);self.SetTextColor(dc,ink)
                if old:self.SelectObject(dc,old)
                if font:self.DeleteObject(font)
        w,h=rect.right,rect.bottom
        fill(rect,0xfaf6f7)
        fill(self.W.RECT(0,0,w,px(62)),0xfcfafb)
        fill(self.W.RECT(0,px(62),w,px(62)+1),0xeee8ea)
        label(window_title(),self.W.RECT(px(24),0,w-px(62),px(62)),15,600,0x322628)
        label('×',self.W.RECT(w-px(58),0,w-px(18),px(62)),22,400,0x322628,True)
        label('Загрузка каталога…',self.W.RECT(0,px(62),w,h),17,500,0x6d5d60,True)

    def owner(self):
        def valid(hwnd):
            pid=U32()
            if hwnd:self.GetWindowThreadProcessId(hwnd,ctypes.byref(pid))
            return hwnd and pid.value==os.getpid() and self.IsWindowVisible(hwnd)
        for hwnd in (self.GetActiveWindow(),self.GetForegroundWindow()):
            if valid(hwnd):return self.GetAncestor(hwnd,2) or hwnd
        found=[]
        @ctypes.WINFUNCTYPE(I,P,ctypes.c_ssize_t)
        def visitor(hwnd,_):
            if valid(hwnd) and self.IsWindowEnabled(hwnd):found.append(hwnd);return 0
            return 1
        self.EnumWindows(ctypes.cast(visitor,P),0)
        return found[0] if found else None

    def string(self,obj,slot):
        data=prop(obj,slot)
        try:return ctypes.wstring_at(data) if data else ''
        finally:self.CoTaskMemFree(data)

    def copy(self,hwnd,text):
        if not self.OpenClipboard(hwnd):raise ctypes.WinError(ctypes.get_last_error())
        mem=None
        try:
            raw=(text+'\0').encode('utf-16-le');mem=self.GlobalAlloc(2,len(raw))
            address=self.GlobalLock(mem) if mem else None
            if not address:raise ctypes.WinError(ctypes.get_last_error())
            try:ctypes.memmove(address,raw,len(raw))
            finally:self.GlobalUnlock(mem)
            if not self.EmptyClipboard() or not self.SetClipboardData(13,mem):raise ctypes.WinError(ctypes.get_last_error())
            mem=None
        finally:
            if mem:self.GlobalFree(mem)
            self.CloseClipboard()

    def loader(self):
        import base64,zlib
        root=os.environ.get('LOCALAPPDATA','')
        if ctypes.sizeof(P)!=8 or os.environ.get('PROCESSOR_ARCHITECTURE','').upper()=='ARM64' or not os.path.isabs(root):
            raise RuntimeError('Для апдейтера требуется Windows x64 и доступная папка LocalAppData.')
        folder=os.path.join(root,'NXOpen-Scripts','DXF','WebView2SDK',LOADER_HASH[:16])
        os.makedirs(folder,exist_ok=True);path=os.path.join(folder,'WebView2Loader.dll')
        mutex=self.CreateMutexW(None,0,r'Local\NXOpen_DXF_WebView2_462b36fd')
        if not mutex:raise ctypes.WinError(ctypes.get_last_error())
        owned=False
        try:
            owned=self.WaitForSingleObject(mutex,12000) in (0,0x80)
            if not owned:raise TimeoutError('Загрузчик WebView2 занят другим сеансом NX.')
            if not os.path.lexists(path):
                raw=zlib.decompress(base64.b64decode(_LOADER))
                if len(raw)!=165968 or digest(raw)!=LOADER_HASH:raise ValueError('Повреждён встроенный загрузчик WebView2.')
                with open(path,'x+b') as f:
                    try:write_checked(f,raw)
                    except OSError:
                        f.close();os.unlink(path);raise
            _reject_link(path)
            with open_replace_guard(path) as f:
                raw=f.read(165969)
                if len(raw)!=165968 or digest(raw)!=LOADER_HASH:raise ValueError('Повреждён загрузчик WebView2: '+path)
                dll=ctypes.WinDLL(path,winmode=0x900)
        finally:
            if owned:self.ReleaseMutex(mutex)
            self.CloseHandle(mutex)
        start=dll.CreateCoreWebView2EnvironmentWithOptions;start.restype=I;start.argtypes=(S,S,P,P)
        return dll,start,os.path.join(root,'NXOpen-Scripts','DXF','WebView2')

# Background preference is shared by standalone journals, including copies in different folders.
# No Run key, file in the project, persistent NX object or recovery of an unconfirmed choice.
_WV_KEY = r'Software\NXOpen-Scripts\WebView2'
_WV_VALUE = 'KeepAlive'

def _wv_setting(value=None):
    if os.name != 'nt':
        return -1
    try:
        import winreg
        if value is not None:
            if type(value) is not bool:
                return -1
            with winreg.CreateKeyEx(winreg.HKEY_CURRENT_USER, _WV_KEY, 0, winreg.KEY_SET_VALUE) as key:
                winreg.SetValueEx(key, _WV_VALUE, 0, winreg.REG_DWORD, int(value))
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, _WV_KEY) as key:
            data, kind = winreg.QueryValueEx(key, _WV_VALUE)
        return data if kind == winreg.REG_DWORD and data in (0, 1) else -1
    except (ImportError, OSError):
        return -1


def _wv_memory(view, level):
    import uuid
    iid = ctypes.create_string_buffer(uuid.UUID('6921f954-79b0-437f-a997-c85811897c68').bytes_le)
    obj = P()
    if com(view, 0, I, [P, PP], iid, ctypes.byref(obj)) >= 0:
        try:
            com(obj, 120, I, [I], level)
        finally:
            release(obj.value)


class _WebViewIdle:
    """Only the NX UI STA may reuse this hidden controller. The COM table owns both references.
    The process environment carries two opaque COM cookies and a window ID, never pointers.
    C# and Python use the same record. Never carry a callback into an unloaded Python journal.
    """
    def __init__(self, api):
        import uuid
        self.api = api
        self.k, self.u = ctypes.WinDLL('kernel32'), ctypes.WinDLL('user32')
        def guid(s):
            return ctypes.create_string_buffer(uuid.UUID(s).bytes_le)
        self.tid = self.k.GetCurrentThreadId() & 0xffffffff
        self.key = 'NX_SCRIPTS_WV2_1_%d_%d' % (os.getpid(), self.tid)
        self.cls = guid('00000323-0000-0000-c000-000000000046')
        self.iid = guid('00000146-0000-0000-c000-000000000046')
        self.env_id = guid('b96d755e-0319-4e92-a296-23436f46a1fc')
        self.ctrl_id = guid('4d00c0d1-9434-4eb6-8078-8697a560334f')
        self.k.GetEnvironmentVariableW.argtypes = [S, S, U32]
        self.k.SetEnvironmentVariableW.argtypes = [S, S]
        self.u.GetWindowThreadProcessId.argtypes = [P, ctypes.POINTER(U32)]
        self.u.GetPropW.argtypes, self.u.GetPropW.restype = [P, S], P
        self.u.SetPropW.argtypes = [P, S, P]
        self.u.RemovePropW.argtypes, self.u.RemovePropW.restype = [P, S], P
        self.u.DestroyWindow.argtypes = [P]
        self.table = None

    def open(self):
        make = self.api.o.CoCreateInstance
        make.argtypes, make.restype = [P, P, U32, P, PP], I
        t = P()
        checked(make(self.cls, None, 1, self.iid, ctypes.byref(t)))
        self.table = t.value

    def register(self, obj, iid):
        cookie = U32()
        checked(com(self.table, 3, I, [P, P, ctypes.POINTER(U32)], obj, iid, ctypes.byref(cookie)))
        return cookie.value

    def retrieve(self, cookie, iid):
        obj = P()
        checked(com(self.table, 5, I, [U32, P, PP], cookie, iid, ctypes.byref(obj)))
        return obj.value

    def finish(self, first, second):
        if self.table:
            for cookie in (second, first):
                if cookie:
                    com(self.table, 4, I, [U32], cookie)
            release(self.table)
            self.table = None

    def owner_thread(self, hwnd):
        pid = U32()
        return (hwnd and self.u.GetWindowThreadProcessId(hwnd, ctypes.byref(pid)) & 0xffffffff == self.tid
                and pid.value == os.getpid())

    def read(self):
        buf = ctypes.create_unicode_buffer(100)
        n = self.k.GetEnvironmentVariableW(self.key, buf, len(buf))
        if not 0 < n < len(buf):
            return None
        parts = buf.value.split(':')
        if len(parts) != 3 or not all(p.isascii() and p.isdecimal() and 0 < int(p) <= 0xffffffff for p in parts):
            return None
        hwnd, first, second = map(int, parts)
        if self.owner_thread(hwnd) and self.u.GetPropW(hwnd, self.key) == second:
            return hwnd, first, second
        return None

    def drop_window(self, host):
        self.u.RemovePropW(host, self.key)
        self.u.DestroyWindow(host)

    def take(self, parent=None):
        # Caller owns a separate CoInitializeEx. Consume at most one idle COM initialization.
        entry = self.read()
        if not entry:
            return None
        host, first, second = entry
        if not self.k.SetEnvironmentVariableW(self.key, None):
            return None
        env = ctrl = None
        try:
            self.open()
            env = self.retrieve(first, self.env_id)
            ctrl = self.retrieve(second, self.ctrl_id)
            if parent and self.owner_thread(parent) and _wv_setting() == 1 and prop(ctrl, 21) == host:
                checked(com(ctrl, 22, I, [P], parent))
                checked(com(ctrl, 23, I, []))
                pair, env, ctrl = (env, ctrl), None, None
                return pair
        except OSError:
            pass  # A dead runtime must not prevent a normal cold launch.
        finally:
            if ctrl:
                com(ctrl, 24, I, [])
            release(ctrl)
            release(env)
            self.finish(first, second)
            self.drop_window(host)
            self.api.CoUninitialize()
        return None

    def park(self, owner, env, ctrl, web):
        if not (env and ctrl and web and self.owner_thread(owner) and _wv_setting() == 1) or self.read():
            return False
        a = self.api
        host = a.CreateWindowExW(0x08000080, 'STATIC', '', 0x80000000, 0, 0, 1, 1, owner, None,
                                 a.GetModuleHandleW(None), None)
        if not host:
            return False
        first = second = 0
        parked = False
        try:
            checked(com(ctrl, 4, I, [I], 0))
            checked(com(ctrl, 22, I, [P], host))
            checked(com(web, 5, I, [S], 'about:blank'))
            _wv_memory(web, 1)
            self.open()
            first = self.register(env, self.env_id)
            second = self.register(ctrl, self.ctrl_id)
            if not self.u.SetPropW(host, self.key, second):
                return False
            parked = bool(self.k.SetEnvironmentVariableW(self.key, '%d:%d:%d' % (host, first, second)))
            return parked
        except OSError:
            return False
        finally:
            self.finish(0 if parked else first, 0 if parked else second)
            if not parked:
                self.drop_window(host)


def _wv_retire_card():
    # Ask only our own session's idle viewer to exit. An active card and its editor are independent.
    k = ctypes.WinDLL('kernel32')
    k.OpenEventW.argtypes, k.OpenEventW.restype = [U32, I, S], P
    handle = k.OpenEventW(2, 0, 'Local\\NXOpenScripts.WV2.DropCard.%d' % os.getpid())
    if handle:
        try:
            k.SetEvent(P(handle))
        finally:
            k.CloseHandle(P(handle))



class WebWindow:
    def __init__(self,api,owner,path,session=None):
        self.a,self.owner=api,owner
        self.stopper=threading.Event();self.session=session or CatalogSession(path,self.stopper)
        self.events=queue.Queue();self.html=None;self.hwnd=self.web=self.env=self.ctrl=None
        self.handlers=[];self.closed=False;self.ready=False;self.thread=None;self.phase='boot'
        self.error=None;self.pending=None;self.report='';self.notice='';self.numbering=[];self.job='';self.region_size=None
        self.parked=self.reused=self.can_park=False
        self.needs_folder=False
        self.number_row=None;self.registry='';self.outcome='';self.commands=queue.Queue();self.started=time.monotonic();self.blocked=False

    def fail(self,err):
        if not self.closed and not self.error:
            self.error=err
            if self.hwnd:self.a.PostMessageW(self.hwnd,0x8005,0,0)

    def handler(self,name,fn,register):
        cb=_ComCallback(name,fn,self.fail)
        try:checked(register(cb.address))
        finally: release(cb.address)

    def subscribe(self,slot,name,fn):
        token=L64()
        self.handler(name,fn,lambda cb:com(self.web,slot,I,[P,ctypes.POINTER(L64)],cb,ctypes.byref(token)))
        self.handlers.append((slot+1,token.value))

    def start_web(self):
        if self.can_park:
            pair=_WebViewIdle(self.a).take(self.hwnd)
            if pair:
                self.env,ctrl=pair
                try:
                    self.reused=True
                    self.controller(0,ctrl)
                    return
                except (OSError,RuntimeError):
                    self.reused=False
                    self.release_web(False)
                finally:
                    release(ctrl)
        self.start_cold()

    def start_cold(self):
        self.dll,init,profile=self.a.loader()
        self.handler('environment',self.environment,lambda cb:init(None,profile,None,cb))

    def start(self):
        # WebView2 creates its environment asynchronously. Do the first disk
        # and network pass during that wait, not after the DOM handshake.
        self.html=web_document()
        self.start_web()
        if not self.error and not self.closed:
            self.start_job('scan',lambda:self.session.refresh(startup=True))

    def dispatch_pending(self):
        while not self.closed and not self.error and not self.commands.empty():
            self.command(self.commands.get_nowait())
        # Results (including errors) can arrive before the page can receive them.
        while self.ready and not self.closed and not self.error and not self.events.empty():
            self.finish_job(*self.events.get_nowait())

    def environment(self,hr,env):
        if self.closed:return
        checked(hr);self.env=addref(env)
        self.handler('controller',self.controller,lambda cb:com(env,3,I,[P,P],self.hwnd,cb))

    def controller(self,hr,obj):
        if self.closed:
            if hr>=0 and obj:com(obj,24,I,[])
            return
        checked(hr);self.ctrl=addref(obj);self.web=prop(obj,25)
        if self.reused:_wv_memory(self.web,0)
        settings=prop(self.web,3)
        try:
            for slot in (8,10,12,14,16,18,20):checked(com(settings,slot,I,[I],0))
        finally:release(settings)
        self.subscribe(7,'navigation',lambda sender,args:checked(com(args,8,I,[I],1)) if self.a.string(args,3)!=LOCAL_PAGE else None)
        self.subscribe(44,'popup',lambda sender,args:checked(com(args,6,I,[I],1)))
        self.subscribe(25,'process',lambda sender,args:self.fail(RuntimeError('Процесс WebView2 завершился. Запустите апдейтер снова.')))
        self.subscribe(55,'resource',self.resource)
        for mask in ('https://*','http://*'):checked(com(self.web,57,I,[S,I],mask,0))
        self.subscribe(34,'message',self.message)
        self.fit();checked(com(obj,4,I,[I],1));checked(com(self.web,5,I,[S],LOCAL_PAGE))

    def resource(self,sender,args):
        if self.closed:return
        request=prop(args,3);result=P();stream=None
        try:
            allowed=self.a.string(request,3)==LOCAL_PAGE
            data=self.html if allowed else b' '
            buffer=ctypes.create_string_buffer(data);stream=self.a.SHCreateMemStream(buffer,len(data))
            if not stream: raise MemoryError('Не удалось передать HTML из памяти.')
            checked(com(self.env,4,I,[P,I,S,S,PP],stream,200 if allowed else 403,'OK' if allowed else 'Forbidden',
                        'Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff',ctypes.byref(result)))
            checked(com(args,5,I,[P],result))
        finally:release(result.value);release(stream);release(request)

    def message(self,sender,args):
        if self.closed or self.a.string(args,3)!=LOCAL_PAGE:return
        raw=self.a.string(args,5)
        if len(raw)>32000:return
        try:msg=json.loads(raw,object_pairs_hook=_unique_json_object)
        except (ValueError,TypeError):return
        if not isinstance(msg,dict) or not isinstance(msg.get('cmd'),str):return
        self.commands.put(msg);self.a.PostMessageW(self.hwnd,0x8005,0,0)

    def send(self,msg):
        if self.web and not self.closed:checked(com(self.web,32,I,[S],json.dumps(msg,ensure_ascii=False,allow_nan=False)))

    def diagnostic(self,title,summary,text,pending=False):
        self.report=window_title(title)+'\n'+summary+'\n\n'+text
        self.send(dict(type='report',title=title,summary=summary,text=self.report,pending=pending))

    def start_job(self,kind,fn):
        if self.job or self.closed:return
        self.job=kind
        if kind!='folder':
            self.phase='loading' if kind=='scan' else 'applying'
            if self.ready:self.send(dict(type='state',phase=self.phase))
        def execute():
            try: self.events.put((kind,fn(),None))
            except Exception as e:self.events.put((kind,None,(str(e),traceback.format_exc(),isinstance(e,WorkingFolderError))))
            # The STA drains the queue on its own timer. No worker calls a window or NX.
        self.thread=threading.Thread(target=execute,name='NX updater '+kind,daemon=False);self.thread.start()

    def finish_job(self,kind,data,err):
        self.job=''
        if kind=='folder':
            self.send(dict(type='folderResult',changed=bool(data),path=(self.session.settings or {}).get('working_folder','')))
            if err:
                self.diagnostic('Папка скриптов',err[0],err[1])
            elif data or self.phase=='error':
                self.notice=''
                self.start_job('scan',self.session.refresh)
            return
        if kind=='number':
            if err:
                self.phase='number';self.send(dict(type='numberError',message=err[0]));self.report=window_title('Настройка нумерации')+'\n'+err[1]
            else:
                self.outcome+='\nДанные нумерации настроены.';self.number_done()
            return
        self.needs_folder=False
        if err:
            self.phase='error'
            self.needs_folder=kind=='scan' and len(err)>2 and err[2]
            self.send(dict(type='state',phase='error',workingFolder=(self.session.settings or {}).get('working_folder',''),
                           folderError=err[0] if self.needs_folder else ''))
            if self.needs_folder:return
            self.diagnostic('Ошибка проверки' if kind=='scan' else 'Ошибка применения',err[0],('Этап: '+kind+'\n'+self.notice+'\n'+err[1]).strip());return
        if kind=='scan':
            self.phase='ready';data['result']=self.notice;self.notice='';self.send(data);return
        self.pending,rows=data
        self.numbering=[r for r in rows if r.get('numbering_notice')]
        up=sum(1 for r in rows if r['operation']=='update' and not r.get('is_self'));new=sum(1 for r in rows if r['operation']=='install' and not r.get('is_self'))
        self.notice='Обновлено: {} · Установлено: {}'.format(up,new)
        report='\n'.join(('Подготовлен к замене: ' if r.get('is_self') else 'Записан: ')+r['path'] for r in rows)
        self.outcome=report
        if self.numbering:
            self.number_row=self.numbering[0];self.registry=''
            ini=_companion_target(self.number_row['remote']['config'],self.number_row['path'])
            try:
                raw,_=_data_snapshot(ini,MAX_CONFIG_SIZE) if os.path.lexists(ini) else (None,None)
                vals=_numbering_values(raw) if raw is not None else {}
                self.registry=_numbering_registry(ini,raw) if raw is not None else ''
                self.phase='number'
                self.send(dict(type='number',locked=bool(vals),prefix=vals.get('prefix','O'),start=vals.get('startnumber',''),
                               end=vals.get('endnumber',''),path=self.registry,message=self.number_row['numbering_notice']))
                return
            except (OSError,ValueError):
                self.outcome+='\nНастройка нумерации отложена:\n'+traceback.format_exc()
        self.number_done()

    def number_done(self):
        self.number_row=None;self.send(dict(type='numberClosed'))
        if self.pending:
            self.phase='pending';self.diagnostic('Самообновление',self.notice+'. Закройте это окно для замены апдейтера.',self.outcome,True)
        else:
            if self.numbering:self.diagnostic('Результат',self.notice+'. Подробности настройки нумерации приведены в отчёте.',self.outcome)
            self.start_job('scan',self.session.refresh)

    def command(self,msg):
        cmd=msg['cmd']
        if cmd=='ready' and not self.ready:
            self.ready=True
            if self.ctrl:
                self.fit()
                checked(com(self.ctrl,12,I,[I],0))
                self.send(dict(type='wv',choice=_wv_setting()))
            return
        if not self.ready:return
        if cmd=='wv' and set(msg)=={'cmd','enabled'} and type(msg['enabled']) is bool:
            result=_wv_setting(msg['enabled'])
            if result==0:_wv_retire_card()
            self.send(dict(type='wvResult',choice=result if result==int(msg['enabled']) else None))
            return
        if cmd=='chooseFolder' and set(msg)=={'cmd'} and self.phase in ('ready','error') and not self.job:
            initial=(self.session.settings or {}).get('working_folder')
            if self.needs_folder or not initial:initial=os.path.dirname(self.session.path)
            try:
                folder=choose_working_folder(self.a,self.hwnd,initial)
            except Exception as exc:
                self.send(dict(type='folderResult',changed=False))
                self.diagnostic('Папка скриптов',str(exc),traceback.format_exc())
                return
            if folder:self.start_job('folder',lambda:self.session.change_folder(folder))
            else:self.send(dict(type='folderResult',changed=False))
        elif cmd=='scan' and self.phase=='error':self.start_job('scan',self.session.refresh)
        elif cmd=='apply' and self.phase=='ready' and set(msg)=={'cmd','ids','epoch'}:
            self.start_job('apply',lambda:self.session.apply(msg['epoch'],msg['ids']))
        elif self.phase=='number' and self.number_row is not None and cmd in ('browseRegistry','deferNumber','setNumber'):
            if cmd=='deferNumber':
                self.outcome+='\nНастройка данных отложена.';self.number_done()
            elif cmd=='browseRegistry':
                try:
                    path=choose_registry(self.hwnd)
                    if path:self.registry=path;self.send(dict(type='registry',path=path))
                except OSError as exc:self.send(dict(type='numberError',message=str(exc)))
            elif set(msg)=={'cmd','mode','prefix','start','end'} and msg['mode'] in ('existing','new') and all(isinstance(msg[k],str) and len(msg[k])<=32 for k in ('prefix','start','end')):
                def set_number():
                    jobs=prepare_numbering_setup(self.number_row,msg['mode'],self.registry,msg['prefix'],msg['start'],msg['end'],self.session.fetch)
                    return commit_jobs(jobs)
                self.start_job('number',set_number)
        elif cmd=='copy' and self.report:
            try:self.a.copy(self.hwnd,self.report)
            except OSError as exc:self.send(dict(type='copyResult',ok=False,message=str(exc)))
            else:self.send(dict(type='copyResult',ok=True))
        elif cmd=='close' and self.job not in ('apply','number','folder'):self.closed=True
        elif cmd in ('drag','size'):
            edge=msg.get('edge')
            if cmd=='size' and (type(edge) is not int or not 1<=edge<=8):return
            mouse=self.a.W.POINT()
            if not self.a.GetCursorPos(ctypes.byref(mouse)):return
            self.a.ReleaseCapture()
            position=(mouse.x & 0xffff) | ((mouse.y & 0xffff)<<16)
            self.a.PostMessageW(self.hwnd,0x112,0xf012 if cmd=='drag' else 0xf000+edge,position)

    def fit(self):
        if not self.hwnd:return
        rect=self.a.W.RECT()
        if not self.a.GetClientRect(self.hwnd,ctypes.byref(rect)) or rect.right<=0 or rect.bottom<=0:return
        dpi=self.a.GetDpiForWindow(self.hwnd) or 96
        dims=(rect.right,rect.bottom,dpi)
        if dims!=self.region_size:
            radius=max(2,round(50*dpi/96))
            self.region_size=dims
            r=self.a.CreateRoundRectRgn(0,0,rect.right+1,rect.bottom+1,radius,radius)
            if r and not self.a.SetWindowRgn(self.hwnd,r,1):self.a.DeleteObject(r)
        if self.ctrl and not self.ready:
            # Keep the blank browser surface out of view while it navigates.
            rect.left=rect.right+2
            rect.right+=rect.left
        if self.ctrl:checked(com(self.ctrl,6,I,[self.a.W.RECT],rect))
        if self.ctrl:checked(com(self.ctrl,23,I,[]))

    def release_web(self,allow_idle):
        clean=True
        try:
            if self.web:
                for slot,token in self.handlers:
                    if com(self.web,slot,I,[L64],token)<0:clean=False
                for mask in ('https://*','http://*'):
                    if com(self.web,58,I,[S,I],mask,0)<0:clean=False
            self.handlers.clear()
            if clean and allow_idle and self.can_park and self.ready and not self.error:
                self.parked=_WebViewIdle(self.a).park(self.owner,self.env,self.ctrl,self.web)
                if self.parked:_wv_retire_card()
        finally:
            if self.ctrl and not self.parked:com(self.ctrl,24,I,[])
            for obj in (self.web,self.ctrl,self.env):release(obj)
            self.web=self.ctrl=self.env=None

    def run(self):
        a=self.a
        def proc(hwnd,msg,w,l):
            try:
                if msg==0x10:
                    if self.job not in ('apply','number','folder'):self.closed=True
                    return 0
                if msg==0x02:self.closed=True;return 0
                if not self.ready:
                    if msg==0x14:
                        a.paint_start(hwnd,w);return 1
                    if msg==0x100 and w==27:
                        self.closed=True;return 0
                    if msg==0x201:
                        rect=a.W.RECT();a.GetClientRect(hwnd,ctypes.byref(rect))
                        scale=(a.GetDpiForWindow(hwnd) or 96)/96
                        x,y=(l&65535)/scale,((l>>16)&65535)/scale
                        if y<62:
                            if rect.right/scale-58<=x<=rect.right/scale-18:self.closed=True
                            else:a.PostMessageW(hwnd,0x112,0xf012,0)
                        return 0
                if msg==0x83:return 0  # WS_THICKFRAME resizing with no system title bar/inset.
                if msg==5:self.fit();return 0
                if msg==3 and self.ctrl:com(self.ctrl,23,I,[]);return 0
                if msg==0x2e0:
                    box=ctypes.cast(l,ctypes.POINTER(a.W.RECT)).contents
                    a.MoveWindow(hwnd,box.left,box.top,box.right-box.left,box.bottom-box.top,1);self.fit();return 0
                if msg==0x24:
                    class MMI(ctypes.Structure):
                        _fields_=[('reserved',a.W.POINT),('maxSize',a.W.POINT),('maxPos',a.W.POINT),('minSize',a.W.POINT),('maxTrack',a.W.POINT)]
                    dims=ctypes.cast(l,ctypes.POINTER(MMI)).contents;scale=(a.GetDpiForWindow(hwnd) or 96)/96
                    dims.minSize.x=round(350*scale);dims.minSize.y=round(330*scale);return 0
                if msg in (0x113,0x8005):return 0  # wake; dispatch work outside Win32/COM callback stacks
            except BaseException as ex:self.fail(ex)
            return a.DefWindowProcW(hwnd,msg,w,l)
        handler=a.cb(proc);wc=a.WC();wc.proc=handler;wc.instance=a.GetModuleHandleW(None)
        wc.name='NX_Scripts_Web_'+uuid.uuid4().hex;wc.cursor=a.LoadCursorW(None,32512);wc.background=6
        if not a.RegisterClassW(ctypes.byref(wc)):raise ctypes.WinError(ctypes.get_last_error())
        old_dpi=None
        try:
            if hasattr(a,'SetThreadDpiAwarenessContext'):old_dpi=a.SetThreadDpiAwarenessContext(P(-4))
            mon=a.MON();mon.cbSize=ctypes.sizeof(mon)
            if not a.GetMonitorInfoW(a.MonitorFromWindow(self.owner,2),ctypes.byref(mon)):raise ctypes.WinError(ctypes.get_last_error())
            work=mon.rcWork;target=a.W.RECT()
            if not self.owner or not a.GetWindowRect(self.owner,ctypes.byref(target)):target=work
            d=(a.GetDpiForWindow(self.owner) if self.owner else 96) or 96
            width=min(work.right-work.left-6,round(1240*d/96));height=min(work.bottom-work.top-6,round(784*d/96))
            x=max(work.left,min(work.right-width,(target.left+target.right-width)//2))
            y=max(work.top,min(work.bottom-height,(target.top+target.bottom-height)//2))
            self.hwnd=a.CreateWindowExW(0,wc.name,window_title(),0x86040000,x,y,width,height,self.owner,None,wc.instance,None)
            if not self.hwnd:raise ctypes.WinError(ctypes.get_last_error())
            self.fit()
            if self.owner and a.IsWindowEnabled(self.owner):a.EnableWindow(self.owner,0);self.blocked=True
            a.ShowWindow(self.hwnd,5);a.SetForegroundWindow(self.hwnd);a.UpdateWindow(self.hwnd)
            if self.error:raise self.error
            if self.closed:return None
            if not a.SetTimer(self.hwnd,1,80,None):raise ctypes.WinError(ctypes.get_last_error())
            self.start();msg=a.MSG()
            while not self.closed and not self.error:
                code=a.GetMessageW(ctypes.byref(msg),None,0,0)
                if code==-1:raise ctypes.WinError(ctypes.get_last_error())
                if not code:a.PostQuitMessage(msg.wParam);break
                a.TranslateMessage(ctypes.byref(msg));a.DispatchMessageW(ctypes.byref(msg))
                self.dispatch_pending()
                if self.error and self.reused and not self.ready and not self.closed:
                    self.release_web(False)
                    self.error=None;self.reused=False;self.started=time.monotonic()
                    self.start_cold()
                if not self.ready and time.monotonic()-self.started>45:raise TimeoutError('Страница WebView2 не открылась за 45 секунд. Проверьте Microsoft Edge WebView2 Runtime x64.')
            if self.error:raise self.error
            return self.pending
        finally:
            self.closed=True;self.stopper.set()
            try:
                if self.hwnd:a.KillTimer(self.hwnd,1)
                self.release_web(True)
            finally:
                if self.blocked and a.IsWindow(self.owner):a.EnableWindow(self.owner,1);a.SetForegroundWindow(self.owner)
                if self.hwnd and a.IsWindow(self.hwnd):a.DestroyWindow(self.hwnd)
                a.UnregisterClassW(wc.name,wc.instance)
                if old_dpi:a.SetThreadDpiAwarenessContext(old_dpi)
                if self.thread:self.thread.join()


def run_window(path=None):
    if os.name!='nt':raise OSError('Интерфейс апдейтера предназначен для NX под Windows x64.')
    a=_Windows();owner=a.owner();path=os.path.abspath(path or __file__)
    hr=a.CoInitializeEx(None,2)
    if hr!=-2147417850:  # RPC_E_CHANGED_MODE: NX already initialized this particular thread as MTA.
        checked(hr)
        window=None
        try:
            window=WebWindow(a,owner,path)
            window.can_park=bool(owner)
            return window.run()
        finally:
            if window is None or not window.parked:a.CoUninitialize()
    # Host only Win32/COM on a dedicated STA; keep the NX thread pumping so the owned window stays responsive.
    result=[];errors=[]
    def sta():
        try:
            checked(a.CoInitializeEx(None,2))
            try:result.append(WebWindow(a,owner,path).run())
            finally:a.CoUninitialize()
        except BaseException as ex:errors.append(ex)
    thread=threading.Thread(target=sta,name='NX updater WebView2 STA');thread.start()
    msg=a.MSG();quit_code=None
    while thread.is_alive():
        a.MsgWaitForMultipleObjects(0,None,0,40,0x04ff)
        while a.PeekMessageW(ctypes.byref(msg),None,0,0,1):
            if msg.message==0x12:quit_code=msg.wParam;continue
            a.TranslateMessage(ctypes.byref(msg));a.DispatchMessageW(ctypes.byref(msg))
    thread.join()
    if quit_code is not None:a.PostQuitMessage(quit_code)
    if errors:raise errors[0]
    return result[0]


def main():
    try:
        with single_instance():
            pending=run_window()
            if pending is not None:commit_jobs([pending])
    except Exception as exc:
        if os.name!='nt':raise
        ctypes.windll.user32.MessageBoxW(None,str(exc)+'\n\n'+traceback.format_exc(),window_title('Ошибка'),0x10)

if __name__=='__main__':main()
