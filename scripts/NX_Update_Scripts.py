# -*- coding: utf-8 -*-
# NX_Update_Scripts.py
# SCRIPT_VERSION: V1.25
"""
Апдейтер NX / Designcenter для Windows: GitHub manifest или папка обновлений.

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

SCRIPT_VERSION = "V1.25"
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
    b"HPd9acyDC4L+LBoGK6/6zVodfzTCu3Ms47Q+JxojYL5ncjxGEVMtDOqS/eUtYdqr5LuAuRmDNPm5aKriS3hRZ1833v778z99psCQ314Dw5ok+r09"
    b"bfj641IYjMnP4Ei/LqTtUIP4TSBQP9b+4OeordoB+C9P6uQ352+bav+siiyf3s9PxVQl//6v/+Nf/6e//u9//T/++j//9X/7638Ev/6Xv/7Hz//0"
    b"3/31f/1P/wH8/D//03//vvVOtP/rP/wPn79Jih/Xv6TBP0PfxX3885c7/j307z7ottuHt7LPyxlGP608+RTfafmpD+37jJ/kVzKNn//wjuL4ZwjK"
    b"iimfwz9FbQ0NYz1CX1n8jx8fVl6Mnxw4xafZptMaDMknWADBTZoxiT/nJgZSJyDfFOVPrUua7w/L3x/49ul8T+pP+E/wn74L+7H3LSZquwIICZOq"
    b"Xb99Bk38Xgyqsf0MlqCogrBKPldg2GfwyZGPz2D688cv9rZA1TumP6T9qR2yj4+Pn/+/fz6+DqCz6ienqdanLNKsarK/tf/z588L+skl4TAHww48"
    b"e8b+fyn80A2WVCiZ/XjHJ2vBwT/b9MuZf+fIz3/QOPkfP9/un1qQ9kU9V2/sWduhikHpJh+gjIEbuxpk21sKSEPgv3YIpmJJvrL/s/se+/Hbl4i5"
    b"e9f1l7avu9GQBO+s/khSkOPTlylBFMRJXURfoQF1lc0FUB0B4XU9v5EiGb+HDQgE0hdgBwhVOiTJe/XjHSNwBcoCmFkCYPxc8yLKv/SNn3Wwg8h/"
    b"gsIfQA58Bb9+CwEX4MkuGKYG+D4vuo+vFGiBpcP4p48vZwFngDwBWTN+HeDXdPwuGVgDBM9g4Rtw1RwX7x91Gxdp8V3TB9AITjIU4Ty9dwGDQXUG"
    b"IDfbJnt/A6H7l7Obdvoc2wrk6P5erMekWpLxT++K+vhS9g0YG1VAx3tjs3+CciiW705/Hxrcj4LmbU4ISqV6G5LUYRLH4NcfrAB2Qe3wXdv3pAfi"
    b"xl+K7od7gavzYPq6NSRjMgBvfbxxZ/zV2vex39b+0ZAvm3846O3sv90fv33k7QrSZ/gy9i0E2DskVRL8rcTfGr9C8PnVCEFy/FJ5X74Y3o1gSL6y"
    b"D6TP3wIB1gIQzl9w4jf1H7fA6rcy0Nyq/QM8++W/Npq/pHzl41v9+Hbt9Kvt7RfcFMNvDwCygmE5URUtgI/mx0+/w6ufgA0pSJ23NW8xoEO+zU+L"
    b"Cuj/9ZTf4/v5K3B+CCAOyfAP4z/+a7a/HRiBnQNImzoYynf4RlBTUf52R/GV3B/fEwMobOcBsIEvhd9AHhQgwOMPzvAViR9H/io/cJSfjB+R/Y4A"
    b"alD/7gxvL30P+dgl0Y+c/q78M0in73D8Ef3aAUYg+Csw4Cxv6RpYLpqg+gXa/uifN3Ik3xsccNPvoR8Ufgd63lcOjR+/zd4/+u/zV/+9dSq/FN+/"
    b"ovMPVVMDyHlLC+Kvmprab+BulUzg4tvHuz7mEGDQNL8XAMP6BSveefEFMG31Jl7f8zX9caBfjf6+8vFHF3x7KwTsqcneQt8tPvieaWD5jZK/ZODv"
    b"nfG2/aNJ1s+kWYqhbd4+fh/2e2/9+yOORda8ayx5q0nev0BRZwAe6/fvKYnypgC062MFDApEEaj/XnAdkNJ+He2LTvzi8R/h+p1NQL3OGopovonC"
    b"53/1SWsq86Mo9GSoi/Grl4H8BHITcDigHfR5AEpfmP1uGwCNs+TbL0b/UN2GEyhi4IWP4N2zf/Xs73R/bZrfPf+Nufu3rycB7iZfAr9Q7wcK77+H"
    b"vu8tBCBr9TuQBnX36+UXURh/q/bjb2pBRnxxmh8OSdt3Y3iHDHgrLt6JPP754wP+x081Kb4j2N+FsmmHXzKmAJEvwD6AtjPIkL8lzzdQ0J+/Zg7Y"
    b"8MekBsX9S0/70TGArKRKQVAu//hf3vmvOvQXab90jv83/eLbHxpGEgB0eAfk451CIJjfGydgCEvy+TesAHAMEO57S/8N3n1hPIC9763sF2CLP3/4"
    b"840+E9jzcwD6J6iLZJt+Qbt8roPmZwDl8ReZe08r75poh7czvyzogKHdULzJTA2MBJXxt8fftPrN14G0pIrHr2O+970VABEh8CcgYt+R/Hfdux2T"
    b"X/b8aL8A5QsA1u955m9oBbJ1ANG5gtRo/y4o//mYgG1fd36H0x9vnP7eLoA542eydcB7xfT5LmcwA7xr6TcF+KPyfrEkagfQz7t3woIq+yOK/mgq"
    b"4AkQ/R/Q/J4n3p3zXRc/Mh+4sf5yyNvid4t4g3T35gnNbwDjfeh3x7z94xcjaH6Y/eO0/wqA/2i5P2aG3zz7uzp8EzlQwT/YwxcL+c4K6/Zd4kkT"
    b"g3kjecsKYkA1puKrje4ff3Q7eHSLku6rnIOobNoV5H6W/PDSD/gDz/3Njo9/zebvKfw7o4fvZfKdPfwxPB9/Cw/wDfLdN3/At1/hCIj6Gzh9+9da"
    b"0LePeh6/PPHbkgVxACQJBO7vKcV3EPza9N2Fv+uuf+Rgv63Lz/8c9/r4f8q9Pv8z3Ovjb9zrj13GencZlXy3lt9PdWECEPMtfAbJ8D7S0haA0Ke/"
    b"bci/oM4v6Pzmrh9va0C9v6mcaNIyKSqs8WEJ7PdxzNQ460ka7KdofuqG5ogMy3z+RJrg+qdvn08RTMK29QmeMEjV8sB88Emq3qckqsy3D9YFg5Zp"
    b"fmrGp6jossgy3z5FlZZtRlT5TwrsU7X3wKeIFhBqaV9bf4gSWbCP+wC20AK4JClRFi3v2ycnWupbJgeEkp86aVgibcuk8anbhq6BuZFUGSBWFVXO"
    b"AFpYhVWtD2AVremeIfKC9Q1sssDit0/LIBlWIQ3p29tCDRzZ+Px65E/ASiDjk3XYtwcEUpY/wd2PX2V8CprMgKcpFlhPgkHyuznA+i//fftkSIXk"
    b"WfNvct+PfT/Bx9888N7AsyprkPK3T1NnafH9A7hONFja+vIVcDc4vPxlIeAUJvuwwQJ47uOHChADgf1SAWwmwT/6nRqfXydWwQnfcizNsH415Sma"
    b"7LdP0hBNYMIHZ2jA3HcIwY530G3gwne81B/2vsPyXvv7hABPvXd/fD8gw5IyEGi+zfi7Z//08e+gj//6603Q+/3cf/PjVw0aw59/Mqnvr0h++qfv"
    b"r4rer1L+3LypYPV9ZU3eEPNn+Hz+JM7n72ugRrsq2P88rkH3T+MQ/Xkeqn/46esV0/s+tLZpevmn90sk9PYtPhO8kpEU+f7IO0lS9vsXdaPf1ytH"
    b"kiz5X/rwrZ/wN2k3qMOJGEJ0Ss4sLiVkOT5lVzfeYwjLYTk7s2/NPaM5tSBG9pFJWTiRWcDa9C3TSIamG+ZGqZlYkgjpUTTJ5cVNaB8PhYKn4/A5"
    b"eqEWHZuvTMh3jy4eH5nSdyMsY8OVZNRrUkZyZ8ZX58UssbFV5upal5uQMMUy6A6mQ++PbhX+68WjR5jPZCYGzjOFoJbj0fqcSp0fwPzEKtdcSAqj"
    b"4C1NYFR2esJzl9fExuBeOkb4DdlMrapEVPHPYUYFqOY+wpHXy4fkVY+eubqE5ziLcJGaiUK9+7r4ilt2JxrZh0Ab7IG/Vbo/Sry4Y4R4Xq72QfkT"
    b"YSro3kd3eZfSZ5t1PG0pOSdM2/bAbsmpcNO6Kvt7oYaJ5N8kOUqpnQ8brphOXTo0t7ZsZ6iCj3k/mJCdWrE2TZeRMzMd1KBkC/OllvusumL+uhhT"
    b"hgsuF9xhQamjmXdOZoLTNr1CYX9VyV55YDhrl3ldOpSqlmKCogHnXW4sh3DbXaoXL5cTfz7hMCYlAgPgyNFi07fYc72dkZXfr4U4knZ6TolL1RMK"
    b"AS0LtEBpiGsBvju9dW5m8dJYfLUnTDsvhToSRWNQptkzKfYS79J8blx0IIg7+tog+BKZdjxG9w6SNv76sDDDgwiTXTUqzB5om3jY8yCCxwLhjOuk"
    b"FwT48FCcEM70fXcgp8IexoR67WvsL31Se68dkZ+UwT4Yes7yWyYW+T5LLLve+kFms12oKdq432pULjn7IiqO5ktiIRaexj4SZcu3p0XlpvRqE78w"
    b"ZEGWGJGYiQKnHlmWe4+HyLKSZ28PznaZJ9NDQTCfA/UY5qm+LDGGO3gUJkt4JfRwfvqnCN/QXSp0crlEAmS64jGuEMpxPXKHKXoojTGvqbkxM36t"
    b"qDu5sWzHy2THrXZ/YSieVvmXunrZDaZC3GjLJ0tltdGRe8dDK/7Cd03YjgarUI9n7tlqW3gjPbfGWwBROMeSVFKhWV4tR3pZXF8VSpdl+quZ9UE5"
    b"kKfF3NCQaFG3iA7ckIhpnrFpGdrVqgL05HiXoizI/E7RwoPNH6eUvaIQVN5Z+mF3kBZWcTQ3y6IgylIS0uDiEAfXBht4LL1GdyN0PKeuHpupFMkc"
    b"EvNzy+oCN8SqyxULuZIchjbSWPhnXSfS5YScqgNVJcXyHHHjytzz8nJuoPuWlfRgP3EhI4XUX5AVxDxK2ovIrtyT9XUupbjU7LTGhfqmfbnbkoZa"
    b"M2KjrXSTdr/Tj3FvC/2ULBrgGI3sLFC/RKf+Sr86W4tIbST19iwpjMafyx7BSa16qdXEaTx1zeBneSXIx2kzcQ2H0ssUniVOozJJU3wZtm+rmije"
    b"to0LwUJPPrr7Jg92shSWWvTSzOHonAXtmlSmM13O0ME1lHxPzO1iegajiRvf6zZuZHd95nDkJNQLTbZVSz7PfdeosN/2zp4EFI7erTXIiEW7nOyb"
    b"hWt9fEMMGtdhK2NIY3ORe56SGaygDW7QkLM0/flKezBVI+OFjbnns+jRW/Ng5SB0c+iJsrI3MGeJV6F4x/VmhoS0u8gmdPLf9KKyvbtBdydo1OoH"
    b"IYnYBbP9XAoCR8WgBEuYDmpO8Wm5Yg1rQfe6ak5RLp+vEcymgU9F4+HTYgT1iWSYvZu3nTwaPr81Dp15WlzKL4uEbQy5Y2bODz2OkKz9pM+3XDWk"
    b"+12uS9fyWLatH/hwOs9MO7CD3F+Rqa9SzIVs9vIcopG8Wx1hX6YTnMmBfVb6wPFv8HaKHsqDKknmfp8fzwdp+0hvBzDDzI+T2JDC3Q/OQSkJYuR7"
    b"qE94Hr5yUmzC0qXuDaVnnrbTD3YTPiMFDTAaPdShR1H6Br5v4/jydr197QWqv5L0qDrCcLcNRgh+b0RzXM8irQhsd9ku+kqgIWz7lGEW1WqP5qTw"
    b"3mSiNZvhDAQRxFA36fU0z6WDaCT1emVDvAPfuRDf92SLcxRGBi99YSDsMF9z0+3WcBOQxypZoW8f0/Wy676I+g4y5T7JTexjJpkcSgkYnpb+GDQN"
    b"492pESBeTMlGpjqG5r2ra2rEHb9aZ8QZj2l4AmzPL5h25CQ3YMrFWNKRSnRx2NQGWYUXGpGO3Z07A1kAIA+tRtTXQFsaCMYwp3FtvbQR0ZuQtiGR"
    b"I8byoRCWswbJaZ2NhA3gIb/ColcRDzNl1nhS5/xcQftDp+Wxp0ssIMeMWb2t4PGU2rqwW8jBJK+bbEjz9dS8IMG05tyrva4a7AQWJdjP7BG3Ttd5"
    b"SHXRCqmQzbunYsCr4amy3WdyH2DnasXXojmRm1by0S2vWNLkKFk43YgjiOeT39Eac9wfEh3j6B5AOm27qGZn6W2VnlIRo8RWisG9S3CK6L3epYvl"
    b"ftTnObRONtwaNBJIoDPdqsw9XatzqjN+ltKIvt9Lh6YNWVrmCLPTOxINs4XljOJ54mqAvvEi8w7XLud0vayZVpvpLZz765Mu4GCUrxOAdrn1XD6w"
    b"SsPeJ1Ke8RSesKmqVC6/nm6If0qe4lRmdmnSHcuWEYHyQYKzzM7EArE2D9ti0+IulHcJRa5RVUMPr0Zr5rjKULKNPCry5Rwel/1AwgxpXmNzCEIe"
    b"IfuL1h5rcblwPJ1ztDbDxADqCY6nbvZUNyUdnhQgSDwW2y0GToeO5fzAmSur+Rlf5KHqWC86tRQJfamibsmsuGakt/FcTdKAWNYGCWaUWaL5cXxW"
    b"TBxdmN1WxIs0Mjs6shI/0nI9UiruBRG77gDHYvee843fzm2Wu+4Gvi2jZFmN2lcNN7QdP2ipsBUvOuc8exKpWWMzdWTgNdLuLStSoKlw6nN54gFU"
    b"PQ086pp1DirnCjOn7OLqIeI9D4XLWGx9pJStFCQ5HSX+YE5YIzM0ea2G26vAHue+IQxHT7dKlzoFv5yRTlYlZz5cqinunVX1GezHqW9DgaI/o0Xj"
    b"tJly45053Wyd7K/X2YxPVUhMeDHYWS5yQ7biDLky0YOR3IdDoltBYoBjXtcY/AXXQjgVekvvV7go0Jx9rEfpnQzt3Kni0KlK6j+Su0PHFctOZ+iE"
    b"me5yVseL4t3oLkvqaOBfdwnDC2zht22pNY0JAu8ZBrV+fzT3KRMnaBgjB8MTWj8rMP96eDHT+7lYWeenuSV8CXXPh8Ubco+cusGIfYyVri0qQMJd"
    b"x5OFpgNarGja60nFwGXLdqdOvGVRZ2rSVqgHJ/aFYrSuB+NR8Y5sj6heWW0sIAbny6ve0bsvi1PjuPXFJCezoU8cYk2M4T5sG9+2KOe67J4rJaKb"
    b"oAvggXwR7GOHGrcCG3p3u/v9QPPOjtYpVziOYfKOo8y7TzTC+gos2Xk9H2kO5RKabYtzdWzS9e+SXXXP66J0BvdYGx5z0Ay/5rm8ikUbiUUdIBKF"
    b"W2zfUJFR3FUaFw/OihX6gj371E5GpJxeTbzUxWjX9cQ4O+XINm8wmMN5AK1sgbSyqWpRCJ6mm1Zd58uJOkYMX4QRoyBbMoKMKU8eXVIM97hPuaZH"
    b"XiSko+0qgmuEMiT7TgZp9wnCEoCHinWPXWWw6TmQnTyFNNfBTsXQ3FGTDlk/W8j8KmmjJ6O3ixi/SvdetjfpBRhk12kQ0YnnQOZAE1GvzGOrQ08b"
    b"XqQFYYSqBQn1THH8fonXqpjYKsOHM0u7r0TsV0sqbWYN5Aw2WwGapcWDrtkDvr8gqU1rcnHdUIZPeEM3SIK8cOJSjHpWMjHulyoyI2ld+0oa5Hw/"
    b"T5HbBLunom61Yqp6Q117qXIwt5QOmBNX1D32sdDwVICjWaVn0386C+E7lnkqT6VzICY2IDBj3kDLPc/7ZewS98bIedGc2Vvp3DXZf4OCb9+Q8Gam"
    b"udfCqONHjcDOrUetYMixIRmzypjbjP5K7s2zUgfj3j8Y76a3R0be5hd5GqsLq40Dr/JhKAT4MbGTzV+f9cydd7glwHygPU0hCAAt9KpiWOj6ISbl"
    b"+XTEfTUfLdEyoI8CY8TDt/xhmkmpLM7sfr7vPdrT6BMxc+mVT/KajkdlwPN1r20xl7w9e21+/7i9FL4QL7QaZaSoTqPlACYIBbaHSzsDl35x9x7q"
    b"6D9LsVWxIqNsj9cIAIfE8CiJq68GcG96I9qXZQyP6NNHR4m9QNFVWn0wP2QsbtxKnDyfW/R0YplLJcepHK94hbfGmQND6/M8PNC7wkyNOsS1+iJ6"
    b"5sUjBciyCOOwkRrER5hrJqxwk3tBsgsU1FxLcXsyL+LL18OpT2Dlegkbw0oJwADFYFNv5R2xNDAseUORTdJ6EuAAcIWlKZMzD0DJV/F6bx+TEyCb"
    b"gggn72qOl8lqZqN9wkI1q72wuZJHsdNNEhbKqElkCM6Jgw/dHZNm+LhB8aZDTwa/KYCI53GBgrwqnOoBm7VyU0PG6iDvBICNeR61649hhyrNtlBF"
    b"sfn3BifBsAjtinrpn9QrSsxLx7SncqjO98XDAneBRfnaHDpmi5FOnaGOu8aUBCWBDE0El1Un5a5tsoNzRQw4bYiMGeiFF226jBZvX5L4dWWldvUv"
    b"EO0u6WCrmOUi6B09uc4e6so1GVzoKONDPNzERrkwHdbTDNVZtOQ9WuqJ80otE7LHUQV0ud2nO3NoE82eg8c835/H6cbA9lC8DAVCjRV2JbwKWghv"
    b"TKmSzCChM4tCz5KEQJcndO5mNexNF6PmvbOHravOZ9wVDDUFkGu3r/mhN4ql8bUSdLBAQfhFRQiGt9WxYa54sDcTbht2jLxqj7BsXhLwHgNTx3Gg"
    b"xDRxyxSz4XB0aRYhonkArO8izKAN67ITZqeAPjUYtyUUxpKdt9piA0KfTlYpVVh6cc4n3HfnC+QB9x/ny9QTLdjeEHPHmbHOa2dyak7sWsF3/OSX"
    b"TxM3sIjQBCwCc9sUaUt7dujG1uKTI1ODs7Od6J6QLse14IAvqmeX0TOQznu1dr55PqtHd5863JvOSeMXLOT5WGLyM6AqbT1o8XAkZxt2VFsNTTZD"
    b"xwbG18k4ePzRs92UqyoJQwvOb1Sf301UDdlSQ/cZJdAzTMQ4b90r3dnkKcWQ9CghGstO09V9rpetxVH8KLSjOhPanUmoTri7j8opBJxtHpDstBoW"
    b"yavtq+XVgYryst3bdk/o/b4fryHcogmmd3fip1BOwVgTCC1xT/jeQPDtlKj5nhThpeckDq5ksRxBViQ1KyKDT1T3O5+cb7wdnPnrDfVl4cmlsgyK"
    b"80rDUGG6dEapzPrsOMJ4+LUEl3A7xLPxinHPATN/6FXzjF4xNOHkJ3AfHld2YyGAlaGz2bMYcum1UObIvjfnOyB56VBC9nquwyY/3dxG33xLy44r"
    b"xN2gvHRiRFw2LGMLJ5i2S+rIi3d7LK+UROSr5qbytbKisCyEyYl2qM+hMYvdBBXnikQEzzv4C7yMOq2eEJVij+rePGU1JMZQCukm1VaGgCNt8IyK"
    b"6cPeoFekKB9Qejqj6Q0Tjot3TqH+PMQmkcT0WX+IcUx7oaI4+iS3jyMl0HEIvY6QtRELrg/3QZBgkodjQMf1J4t1Mk3i0Bld0vi1Iomx5PfBwHvS"
    b"bKi7G9znW3xlUl6Oa5JhsAIhjzTzSjRhRkcOdyYoYcjEWUfc/aukK3NCKFJzbMP2uq6Vw3BLEit+qsVIoz52xLaFdBMd3382NlJU8/N1U8ZnejcN"
    b"mkDjGbteRqqSwr47yvL1MLubAcXlzE1gfi/ACN3s7F6dOvcyc9uY+WaNtlFUVgE+vBKcy8VOAq3wMjLaaXR3iSKk1rXPBSYOGAc7/jo3z/7YbyOF"
    b"pvTLVB46INQ5snTrtMOzZ+Ut6fYJfeZvqlgZDpje7y4ch8h5d/Z75N7IgpMI1yGSvNkgWBAhRxkX8y5Cm5de0LxpSteec7/Ji94hBzly+uKq5NpV"
    b"V1Y9WWFefVzxsBpqAK4YW9nGhbuS+uyne8GhTcGObEApizxQgIQclVWaAWQuA6WLLsgl/s43l1a93u5QQNrbHRL6Mx8RMwcycLmzRQPIou5dbo5C"
    b"cK6GwlN8L3YjWA8r3W4kYt2ZS/pqC6G0n1Q6CwDt8+5Gni1zWEWC4rGili5+/Mj19KlqpHC7eznIFbYv4zQPJC9cd6Z3WPZ8nLIhpUiaJYnCe7+B"
    b"FXNZQbZ6tlcHf75My496S7R3WH2lHC35yc30tetrEyCQFifMUFjA9omE5SDFj05icxC0DWYhXj7hCC4/BiepF3PdphFfc2aZmeW4nh/ii1ZThVrG"
    b"U1flmc7ht+aF5TyDQzrKzK/zqziDVsH0YPaQE4NWKqlZXbUw9XBTx/I2HQu/R3pA3uor7FFLhLwkLdmmshZOcfswjrPiLiJStsvQu1AH6BckIw1S"
    b"hfwi7AANHs+U8Ea5z7BKb/wtZflHXzlptIT5ohdhdFS3cN8r1LKNJzEozx1p51c8uV2glGXG4VdgzaTBmE/MK0Z1AH6yYxqEq8VFRuYHnPk4SZdj"
    b"SfZbE5lVpTPiEdaPhAwxTV0O/36AUYbGKll4tceD0UW9ujucTZ9LNz8RvGfxJWc5If4YNaaHR8mPpwh17Esd49t9Y8NNx7XjruWoy8cHyQud99L2"
    b"C4wM1mVE2BvS2MOz1TMVKUCh2al9pRe+ji5q453w8LSg2LSid1zx6JP1oFFZZbJUk1Btn+eQzaoygy1mnRYDyRNNT85C8wq7KiaftAhaPc9XhQVJ"
    b"YFLkMqqbWrdP80Nfc8u54hQuPd0UGiw/zWetDQXr+UJV5GZb0w6mADw4hbkBj/nYjsXi34SSC+0KExUw7h2Nq+g3AbYOrFBxrJC81LpCyXGTWQvl"
    b"LFLTITUNy8eFcGvOB5C+ToHdn+vGPV9RJOntYTxL+xlTY2J5dvpe0Wat9oHHRofjSwinASIGahXtoniLCTK9V4xiMi43ETpiQeLrcrsSYqDPGHua"
    b"sBPLUhV+eYbnmhwYd0cv91dVEkfZOMOF2OvmoaoliggxslQDTxVtjK5gHi2McVpk3vT10TsbFle6ZeFP7eirKkycPZjD5hiZhQtyluhtcOyoCabS"
    b"56wJkZtzFnBznNBBFTqI3jjeJBXPvJQCigicYSkFh8qudi1RTSYHecGp+jM/i8h9eq1MuE+g2ks45tPDj42nP55a7dT3WIWCYaGBBCp4uvXuFhO3"
    b"lztJvzSFwqE8e2TiqmSm+Gi5TaxJF645xXr0NvJIGwACtqM4S90zEcXEsa2BRrHXr712np1nIaaaRXQKeBjS8PBO977ROSVGZueHLT93FOXi++Ab"
    b"0uIYcsGdvcF7uVt9Ze6RMy66fQv9yO7Nmg/vyU2r3aDZ1HN1PryyNMR23UTj6vj55WwFcnk4g7aJj3rtChpxLgr6NIzBSB9Ed6rtTBueY1Ieo1K7"
    b"HnvAxLVNcxqTRyq9PgtM7u7edfD95lyUIJj9hrmRio5EiaoZhl0rf5HVwiG9BTNPPZszF8aY8yht4fyBZ/YWBytTp88Ll/D3ODy8e3u3+dwYquRJ"
    b"QxqmZGMNWn/FxaS/tonat7JqU8cSGAO+vp4vZ7WQ45S+kPw+z8mhb4jLJGvzogUYTxZrw6P7Sdw11PIfvAhn3vqUq7m1qgt0JF4YsGfEUaksH8hC"
    b"5CVa972tisd1azZkZ/mn+jR6x1STei2GM7MIkcBF9MkJj2vUwvtpSm4MZrq3cUigbt3nQByRiDcigzJ3lp3xhrwffQz5lcMZEd6IlPRYStdHj766"
    b"KQF9uV56NGJOmXC+0NHqHJQRNTiuIsv5fHnAsllgr5V3GCrrR/ql1pTnBGrN35653KuZDybl6+RJYgjG/bCc0qmRmJeiQxHO8iZsr1d8kykmRB09"
    b"fOWrR6qnxxSqfbwgMHVE+vx6xLYwEQsZQNeVCeDAPK6DkdWv6MVdCb+8V0qBZsfNvvKv6z0piWeikI0UhybDUrMGX4Mx2h4+0t50KgGDVEnc0QPb"
    b"hH2Pp8m7STzENIzEsnTj3YaHB/fXhhd2BGUQ4v545L4GG8YaWpdI9GrysVuzLYIp1ckueTAw0ZpX+9iIl4cNK8KLe0gnTXb5XMWVTel9WnsVm0Wc"
    b"mJL3lPsZBY1ybGumjA5x0zyFq2Cdl2Si2rslUonUag0VjKu8MarO87o7RHBUaZsoK+rfcipTJHuU4SQVnYi/614LGqS7H5vEbs+beoeP5VlpiIB5"
    b"KcBf3KPUG0VxPeSj0MmCbaw9BXwBKOVL4QChHEdmnvstcuGTzoUxIzewNGze4l2516m/43pIB6ObTSE1t6wVFSJxe79i55prSBHtctIwSwmjF3yF"
    b"nc2CrTyLccgMS62kaDx05LGFg6caKrdTD90uSbK5wS5HT+zuqQ/yqUDn5yZfwNiAxNhrKY4ccWp4VoOF9+EJJO986wkB2oRxATP5NbrhQkI8NxU9"
    b"9TjsJoITHwWaBq8zQiUlFddeI1RpEL2a9aWc0TAuXGfa+gOficURWyKSJbJfI+lBZKNHtE9EeIAJsfMYZ4gloxdwBvivL15y/ZJjbzjhtlD1vo7I"
    b"t4jIIDIt1mnojDuB8ZFx6V4oOixY14VJlbyC8bF0Q1rh1lVcmu3V17kNQsw+58Tlx2sGGrU+8hMb58O87sHNYWD4WjnuU4svSuohGNJi5OasDd9f"
    b"tCfhq3aXPweSsjBBpJIKTFdzUtOXGwrbDIpDrAs9HueTnGA+tDhExA3YY2muOhjSuwOuQ0E4w27Qn1wISpY42p73LboQq2P3GFpPdDHajhmQvr/e"
    b"ymV4edpFvbkCMdg1k4DGcRyuqNbH2eqZoF5rM68PqGk5+nV57VB4vlkGabTKouKjCt+unIJd+Gu+WQJ94VhC2mD4zPun9XlH18VOkvJ0KdHTkzE9"
    b"2Uo4go3xvW8C4R6EEfukoxw57X4tP3E4kK4QqRP1OWlT6RJo3p5smtDiXJdMTGK/PCEAU+quwMu0cfPlilEoQfuXEU2Kpr3hBMH1t9Jf3Nw7Cdez"
    b"lb8kX0ul1X8AGzLlWGtau84odCdZdLin5DYfs08QWfKUiBDdF6FPExKd2OVcGJeSfyhoGzSdpULaqN/jF9QtnvUSZEgHcxDahRDCAmfrt6TRbLg6"
    b"iVhqgC5iedRTn3eJ4xHqhYTUZUa8M7a94ExQw1v18nfBmQrUtjmRzh2b8C30QlIzUdrBTGEGJHk+XVvbEV/OB8yl3pIb7RgvfSfNR4x5lipemvMV"
    b"UY9uzeYhX9XHnQz6uJDPTiMg1VNrwmhfd18lGvSl5etVZDBaV5KI6OBLrBavQQhj9EJhFkJg4xNqnzLlwfUpm87hdmTPtnxS99A/zTbVMCFZyZuA"
    b"HfnT9pCtfPhJLZWNKyPs5Wg477ndzxdZ6XgpcWWca4aLH6zGDQ8mSkePJvdvrq/fUQGNE7ulFFt6MJ5C3kZdEw2ga8JCGH5E/AMRz2E3wqlEssSF"
    b"bF/ChGicsBJUvwqZ2lfcBCLvBixsxoHo2gU9ZbrkPRtdO4g8Z3evq6xdxZkKlSYrRgQygQnF01mTafpu9rUCRelA5gEeEtGilzkTzBuNlYSwXB4a"
    b"7JyKjG/oLRv3kdfiwuSebEpxNnQ9oeencGJ4yn+d2hmhHvyu3RlmUP3JOTT7Ih+1pEuPUrgdMVJRsKAFIneTYju8x00vOPwEokzalLPNNzfjRejq"
    b"jRJDrFwVYBblTVhQlP4md5vUJvY5QroUM7BYHjR04B+8X8C53lsHu7FcH00r5ZGvxym+CPwUccF4P5l1WKK66UsFtOy+PbETdbhXd+JQgjJZO4qQ"
    b"pCxr3N+X9tTFj/AZJmrhPp+RQrH3yTrQQCvHJn5MFqqEF2bolqchePmiCex8zpzOmSpHl8156X3nZVWLfyIWOtIJ8Y5neeLB+rnN5y0PHnURa7N+"
    b"eSnhJA87m01LeOqkpPI7QcSmBrGKZbd8cumuj/1AYXbg7Hkwi/Q8i4jHTnzsjdZ98Yt9Jp5dlzGTSSGab2eIBEDhlvjpw+LVMwZ4w+NyDuvXDUZy"
    b"nE/kKr44mbwmWypz2Nb4Y7pSysooUSlRgMeSmZZlQWkI8PlQbg9UIKfeZKVnlFunFDXKdk5YXtWhNRICHfKu+y0QXPw8qre72FyzR8TcuuGRt5Ps"
    b"ouRj8fMZwiKo4U7NtHmYjwcvbcNzAxlZML2lL+xF79s2lm5003Io7OcmObGBFqpBZdtWy6SKLiKJx4fc4swXdwq65+W47NdjxuSaM3QNynEXb4gJ"
    b"ttRkmsYiZMhNZl5YelofnSc/BeeOFQQmUWxCsQolsUxs9aKwrUTJRBnTbjV7XO3H88mT5nRJ8EOlBCkncN1T0duQYA69+jjKXusefzpF3xI8lty4"
    b"XEVdYRv7aoQEaFhsawGjDBWcnb0YthDVH6KH1yLZ8dyFtUgkW1OPAKPvgifa0dLVUR7U+VlrK46fWNrxDqEj4SxGr+1Uy6bp3xdSy4gmJyAuYJ7i"
    b"DD/XgW5hc5Qhmj8HJGNgGLQeCGuKnA5rD8bWu15MyBlet8VaIyxxX08JJ0PrWaIdLEqM6A5GPLH82b54zWg8bkWM8Fda6y4JjHAt5S4PNDjn6OIV"
    b"FpZiERh8rIfu7snSZVWzMbMQbo01b276iuZYzPPoimH+fAhkZ11pRC0Dscb5+ykxZX9kcuNmuT3wnR3Oc4kJWZ/GzHYUs7ph5ymETyLrhh01MOfb"
    b"eY76yGju+9XgEV2KN9bnCeoU13seuph3TW703U00lKfhazTutPCqjkWYaVg3rmOmrXA5Pz2BuWwQnr/UY5QXbvcjnxKOudJums1eTlfgUlVXdeN8"
    b"S/eEfqDnnWj9aX7Sclo/ThChM0EpkvvO+zTDS8LB1CzFjyfJikTZi1D1lrBsRHE0/ShoC7FY2TxLCdfrd1nkn8+2v1g0XbLKIXq9cJaNhPJRVc2H"
    b"SWXYRb3lr/DBVlm+G8Vg3TdA22TfmkWJ4wBniiKje3T5De09jfZu6Ibf8gdTmZ1/ireO6vvYAxMMh9Ly0HNRvMYbfFzs0+kGpqKNTZLHXbdxIvcR"
    b"JAuujgTvy5KE+SQQ25TOJIZqi6xb6FbtEAZlPMOI8M2C2g45ie4VNKdDZ+U8u1viLnDsds/obWWAyzTRK7jdqx85ptCscrIUiIVZ3q1LhDEH/2U6"
    b"VRgRo/G0NbMla7NVLlhv3Vuv7oqgllFzRga9f51vUHaFkiHOOgzV46d/5wtancw9r3rnUW7e05n8cjXUkjTuZ/AHgOUSDbr+IppLpww8EaxELSiL"
    b"Hr+WNIVxrAJ9zMYVAhugNqiyeSNpWW8VQFEZ/T5gfUr7Si4GfurU5mIjdtXbRztn7r5nHMex5ipqxQo3+hI+xWp7ve59uM39o42J535YGnuVMp2M"
    b"8y5/3cmRfa3eUpoarz5n6QG6jMLMMFQ8NwQnqsx4kohTdZQr2qQZtZbvhN6TDdqA5yvL4WZs6DarkDukMM2jv87jFJ2S0+WAMWzuFaob8fNFu1Cw"
    b"euPwAkyboP1N4FPV+zV+ilcrrzGRWZo5kiIMaVJpuhaJjp/cEOI5SGChXU4Fr81iYppe/ppjsVPu1GbwmUJilC4OEd/317sZX4jQVhmlWtEbPlMZ"
    b"HcL4ueZASRc+hjWSEV20yBnVJyDTF+x1bcQMdPmSTvRTYWqnqJjl56LjYAhZsZB/oKx0P05CgqJLWsqJpnfE+ebiJFW8LpGu3a9Pm9lz0aqd0Fxf"
    b"0i7f7/rpMl3F8P4c9cM7N0l5m7dtNa3m2ijIRmCrpENSfvPqw+j6c5vpye1B4fWO3TqHzzTl8oT6LoPTdfT6bucap77e90HlDoounayootIxc2fw"
    b"+LwMar8Kn1ODnZgW0cCUM4czoJpVs+9r5DKbyr9sRCKT5ZmiAlgl9Ueo1AdbC6zVpGHLMK9ypDVNm4Mbe0YD9ZkmUhDHxDozhhXbjw5CB5jK0uYp"
    b"uu6djlKS1/jeOrHRvdZuNvXMxpDaIl3YUEp/3Pl4U3J6A8xkuR9Boe6nhsrLIhTyGdZYZI5vEXZNbVYThqsRQTMBZsRsS6tuQg2Ba0gzSPEhGrqy"
    b"68suyc5SAwsP7zSQPSgIak+tjGyaZ1/t8alvGCS/CZWDc89Tu4XVpU0zFp4ItFHTk3p3lxeWD9BltvYhpzPNTaD75aUqBbH561rWDSRdJdRQ+nyO"
    b"HAqi0aVFmT2l4o2ez026Neyxn12a2XZVpi9TWCmuTnqmc30O0R3d+ZfVL1N5UuiOkBbjAR8boW3knT9BS0H4Wsm72vUKdRFgvkl3ZQQeUnaDOoU6"
    b"dYRUvHCjbNzR524FQbdMFWXrlflCgrIMqf4JM6ft2hMjcVufgiCErGIVNMuChGeoODmHfCYrL4+YKIOmC5RlMynGZtBiSr49HIfsXes4DNBol3Go"
    b"puvJbgQ/7drJQ5RTGgVuM7GtpbuQkSap2p2CSoUUckv0jX8+Akgs9IXVOOP9H0oyClAXlHFjlyb6Ugu4OyITezeP82a42DW+vLDoOo1sfAp2bQrR"
    b"0RbdgOFO1wSVncO3AT+71e2Zuxczzd1PB4qo/j52hflcJSN9gK5mp92V0iTnBSZPtMeJB1Sm1TzzNdXBiN8psItPorYi0LWi9bB9Fte8yGw1FXJk"
    b"FPkWjSC2nTbEbqulbNc2tMhN0q8z3m1aVpfWvQTNsbelIPVetGDtAlGd21qZClWrz3yuOLkk1W3wfHUoVXq1n/tPdbyJCo1RIA0k8SZanKG55d00"
    b"q453imN/2TCtYNB5O/t9IYz6q1kSmsOupR8QN/g5Y/ZlXlovnTmh4TuJbjtxc23vHNxgSacK3YJV+XmO7ZdxP1FXvlgTvtkZ6Qmalct3202lJt0G"
    b"nMGATRXXI/ieXEqaCx7JkYybriGIfH0ZJoxdiiohKuAF4/TwrZLf+IEPAr4ZUK014kHpUOtGnulKArIVB+ZVqtbNX3RvknID0BexCHaupIi4Xcsl"
    b"UTnZXQLJQRaX64y16Nleui+Ss+uUC+ZLmf+CFDzJrDNt1B5EewXNgRng0juOjEdRdy0GuxmXBTBLZwkHedGLG2eAFiANj/Rko1qfbQmPW4JZ9EMv"
    b"HTPq8UIQzw9nDLS+keQXV/B9ebL9nW4gRLXiVHI4x744Z/ieLpmNz6PjmFyQW0i9v9CIEVTl8jKgVTsjTIdNnG0SJ8Rrj8AOJ3iij2hnrzi0nC/X"
    b"K3PqcyV9PIl0VCdIWlEFPSkaJLqxoqsBd/VM9ITDcwBuYtsxQHAfhHJGQapHBifsVo8Llj0txOli3YGdRPFqMXfH1EdNxw04Wub41/VJPYV9PLLz"
    b"RjZ9O40DaGCPczWbCEHdO4I4+2HaSwFPFWIV59p5bs3tIRg0esQ01KD7lbJ5IT10396UgMSGWk3HG0NvFan37mvlZCQgu/5qveDnwi5J3MzmUGB5"
    b"o1YbhQxncXth7vVmqsaJubS8AudEqfaJcUsYaAq32BAW+/2qs2cuFHuxZX3KvEl/KK8Vr+0L57fPDHedLNG0AYW0kHoc/LFcTTMW5tgGeV07rnQJ"
    b"XGqBDkw/YGYbMXU31jzY0NbAgOiOJcO5bAR2nC6os5zTbHiUR+QLwowTfQ6l6YW0xCAISVcUc3EWFaaMCIcXqToXjRKl2t5iFI1pR28DbOhQZG2N"
    b"HNVo+arT5PoGWD5yIm0OWRfRKejcvtNt3XF5ZFrUidJtcu5C8aTXL9/JrHAWn+zTCvi69uNQGw9+ro9QEior2K7GpuLlBB0vVghSdQn6127beFCZ"
    b"wnGyBWYVZza3VfZROowxslXExzMCwzQqXBcqfkiwVXRPpa4yUDlc0VGS9bR3yq4f4omMntpJCWynNzqLc40YMnIaTK6Ou+SuxDz4YlOMzZvv7P4o"
    b"NKY7bzJ7iPY6azPK7S+ieISsdN5PsSqwQs7IcDaw8shX9Rl59r4YOCXNjGGtP5PYhI8mwek0gF2m4pBYwhfaaV6ZuD1fL92qfGO1LXMsvGvtGeYS"
    b"a0MgFv1OAthQ0ijSjeGGVSm+dm6CPoT5Ph1Hf3pm2nns5jK6rxb36AUrImL7LNEPwXav3UQivoLd49XQNlZXL6fbcB8WfsQrVYEnYBK+Na4YgFkx"
    b"EHCHLCP7tFxnnquspsoK5ARoLYeOT1DT1prDL0meGE1tuhHlnf4mIx1ZnNOEcYRVorWcLGmQsJdME+62nA8SgkM9at7i9RGQ++agrsj5oeCs++7U"
    b"jYhYSwE7Dsp5XMQUyvwsNLycbZM52xsZCXXyyJW7F7LRpToU+mFzc5SD7xaHFED6TdZP4pqn5IYo1tu1Wrm8NS8hjvkeW+DIaFJiKERM5jPt1AeM"
    b"rRaMnqcgm3kmSq9MrTevDTnfMW4rJvPa+YmpjjycJJpi8DIHxc6wUCgWqq80knWCMMw9rPBTzpL10aC4VXsTH5yvrr61hjml2J0LWny7HU7lYO6A"
    b"8gt3fz3ZVlhxt7mEtNy6lUHZaLZHZsU8L0YqazrL10KI7abHSGTIzTj8bIoC1l8mwTfRfBsbG0eTPto6C3kIDzq+97PNQAq6mOS0AAh1XzEpJGo4"
    b"jmcnm+DucaNfV49yXwI++y7K1Tl5ifO5pzWYdwsWGcyX35AZr9C9aTq2W8ozamoUdS4mClXFrpvaTCri1BB4XaHXYbrWSMlelIfA4qrdBErd+wsA"
    b"/91DQ4dZAX0QOUwS5FWgRbdjH6KPeAuzEohMlnjoOy7myNUzx7N2gVMhy1Odvwf2OdZe99a9lgx1WSYfUlkvzcL2FadK3+B8t2foFklc6pfqZYhV"
    b"P7uGhRn6ldSSktc8cHY4DsXHeMLyTssNU9L92Flhf7o3Nqa09BD32utLpmHVLWNYrzKriiex8lw3zqaz8609Wxm1tp4pK+sjyo20kS9XFNHQbEFn"
    b"I1A4Oz2ONnNHve764nmJ25E3cavbRbLtn4ZYnvBAYD13ZDVCIAvH8LVH+3r5yIOXkr6YLuSgkvgDqnLDKu5RynDQeV0rpT+v0wgJcah7vB25mrDC"
    b"8nEkIR8Z+ZWrmasWS9rmXcOShcqr07EwMtyLLaaTxN6EpxpWUe9KzrOQNI6e/FOgrjiX8gd1VgnboQfPHJD32wpxW09RchtE7nLDH+6BeJjRVkn6"
    b"4DCTyvCzXMBpUaVFchLhYozcabml1zaak/nsLHpIOrexJigYcFjnSWZrxRhGa05jQlk3BjoGV1jky4054EboGocNU8/HleKeDiR6Nw4A1WLPSCZT"
    b"4+tMLtJgmn6XI+FLoU7SoHGNQIocQ9/oGwFm5BelZwuyRzHq948Xg/M3+/8m6zx2G0TDKPpALOhtSTW9953pvYOBpx+yGY00XsWWk1C+/95zIkwK"
    b"XzD8a/6k3wHNjX777mjI8H3pskhIauSpa/K4RVZAPdOG4eOJAlwLmgqDnSqoO/N63LKJ3mKDwy/LOxZe1Bz+tMiiG7quygpyu4FH+TCE2x4JuMur"
    b"XRQOuhpAJroJdLYVAgTkEyK9JUmZ5+Wxrqp6PE4/L9NJfxf1L0BHJRDzwmnw3gWHc/KbV9W7itp8O/imLNUFN3Z8dL3DdCGuNq/I2e2+etVYBZvK"
    b"/NBz4meYrKSjkmnCsE11Ph/R1younsY3r2uTd0hI6J+rehJcCqyC5vJ0DPcbf06PK74pvlwZ4VCx8fV1L45BPKvcqcpWfAVW+V4D8PRXbgpc9z0j"
    b"8uS6fsviiiGG3SBCPJAks10XQ1MPp54ldZmGOqUuc2sozCrLCubwhiG2zdoYqvCRZZnl6kwP9agjufZcbR9WZYEj4koSLy+qf7UyfDzF8jNHRLoo"
    b"BUijBwe0i5hJXq+J7Wa3Vg3gdbsGL8Y6HZC3nSUh8w6TgMEfORyBqS++j3dq8/SR/hheEPiB4Ai168iMoJCgKqLffdvx5J42+Hz0R7iC9yE4st25"
    b"Nsu8p6rR35c3+hco+PL3kP8+BthVHPP5Lcfy72NS//Mx4Sr7/eeZ+f/PFH+suwuju2wS7dVIP4l9nBC5ruRuaMZFDcbvRF6t/DnFzHCb/hI5gMeQ"
    b"YCQtWoxODARXWjyWY57JDe7DwGHNcyhjLkWjmyiCGSu0Br9JSHdnueNshtGtpsqzQTpKYh7BWxyB/fLA4Ne8/mQVMQQywFfw4G/AdQH1259sneB7"
    b"rCtbOfSsF5q7kOsfpLf1TAco5H1m5eafIhvpuhfLHRiuVlZ4ePvNffG4E6UTCRcInV69wZ3a00eyxyqTyg4LIk2gPoYExuE9TxDBucn3PANtgV8F"
    b"U83QM9to6Rc8DuB72Wyn8fluUvXG5kyO/W3LrIPVC/EslsXy7xJrS6yrSWeUCrxg2sHz1jiKc2eH5e3xsuc/MnhAi+gv9qi5jtIxQvMUgCo5sm/J"
    b"vj9177aIbfL7aW3tY4zDHkLW/1ALNdTaW2AVj9funoPPYQZgkZIwIKhUY4g43Khr5fdOdZsWEvqiU7nSCVMBLd6gKJh8K0aFCDDdm+iuLOgfjrW3"
    b"UFMarppUrurUyn7nnLWnTrmzUYFoHKWHJmjYImtovYE4FjcdfpyRRnZJ2BDOZE8H9dfnj9KVdRweq+rV5HlgkZp2XD4KH1KL4Ueqqb3CKumMllZc"
    b"mRuA/aiI5gR8Mg18mQHBpUNEizOqEnkhl66GhnsGzLy5oB06bpuIZ4xoeHs1yYQp9j4rQh5sehdNmVnSOT3mv9reAwKVXqzNhTk0ImFIQw4qcCQA"
    b"uGTsW9bPNAw0xJxbCwRcuXNPXnR0aUuEOE6UquPcb6ZBWy7X72G1dz4062S1LeaLtRmakEtvtVMbCz5m+mnlSt74vC+vrqIr4fNhMPXtrhl+F8Tk"
    b"KL3o9CXZ3pX7A7eQUxKm5iGGNWx2EyDWkb6y0oyKLn9lsYFfMiM5I96biKUc7QsryrjKSEBysIJZvYLsnFfttxcjXuycybcjja/7bSKvK32F7Zg0"
    b"ppn8/mbhp6+oOUHUuRbiuDjoh69T9O8qgjBoHfRtTZBbsE35OW/Wci4DflhBqMPPgdqdb33h22HOBjtq/+dm9u9SOFawY0P1Sjx1Gl6zPAN7lngt"
    b"jj0OfutBbXRll5xQfVlr4BJ8kyGxYMZ8cmGIW07IRfqXY0hz9vYjalMB753Fbq5sGA8gQ+AAsc6e8+a/S/L3KsccIZsgbRkjktfQJujRQ1Avwiz5"
    b"w6xQ5HfB6ZOZPJsUydye3vNro/FdkrwLTjKvrgaoVY3mXD/85L0qroogy9E97oGVAi3naOHPMRKqYwACLQKUeM7abOCl1X7xjqcvy+Hth9aCbiup"
    b"kwy9Eo2u6QRigA4iYMbMAVy5m0TH4SlwffQf03jCCijLg4eI6MRnBETRMCF7oCd+Nzvu9xfKzJ1E0yVcCNNRiQ6EAe8GZ7kUwXR8Dwt9AndJNxB4"
    b"R7XmMDVYUOM0HyYWT1T9w81QQNAtEanA1o8VwHGDh3bwWL1U6p1t8yPEoyCfd1Cc7m8sJg9Ya7tdO35pgoZWRFMSHfYBBDsjOiruUSxQbpGzMLre"
    b"LoSNOMzujnHLZVg4OeJ65j0KnvDGnM1ERzWgWFWe9/ker/n43AHr8DV+ISN8dImOv5mfErA0o1MOE1Ds+chmRcEYYVylkjidkZ3RphZvWEcjc69b"
    b"obvluaTKFGAggpX3RM2A/sR1hH3l0Ydz/a5pC0wcyibHDBS782gX7wOjcuTk6hF0Sp0Wdfqt0Uo2ZDR6geMLRhIlGu8zQExfTf3S91GWHgP/tnca"
    b"cJ8LvX3FMjAsG1h0z7SeCspY3MenyWaMfPpM4viCQWbYAdXefbLYP8zXGAK8FXQLEjW2B5lpnzW9uUG112AwFCKRzSczvi8dVEiSxzzujWQZ0Gzi"
    b"0ulFwkN8GI1Ngj6J4vmt+WT2ojXytGJQMHxi374RyFeCLyUl6pxk42t1t9Tzw2JPyKMt8xPFJhm2z+2pOyKh0WRIbBTJPRsQRR60aMVibyHM7tsx"
    b"GZuZ7EhBpMUX31MPEKc/I3CBPvbZaYS2HtyyJKqZmrLWbi7lc7A7+89K7p+fdG0/C2PKQmOqmNloB2vqyrvqZ5hnsAypxiqWb7xpA5ij5iK3l4aF"
    b"PkranBPTfpo0driNxKBZqrexYnhriuq5nbc0XuAwSgFhnbk/PjvMa8xbP6lwvxITEJLuAuhm9FPLtApFhZahq0jmb63qKOpaCK9ht7+m+GLNjd01"
    b"pnBdJwyvpDJc0TRHNRgoB3yeDkUOcVJ0Jw6rzht+O3zgxrm5n/iG+2r/2C2RxE3kvpiMGoluI1nDo4nMUfryOZ5pNuk8U8xmrX/j+TqmuBJCLg9G"
    b"zdeHuAuXfd4iLjSaTojwyCq/+ZEqFp6BOmS6GQcZPMmTZhSoDoe4vcDXkTPo0EYm0f3enam3SX/3yu7V+oB/e++KTxzfUfJLZaHgDgQQWnS1RJzC"
    b"9kzVEl/W++UAc/0s3AdwadytYN32LR/Tmcb1NsQeJ/XoF1negbnWwP67TMz7oIcnUwAFVieFZzRps3e/+MlJa34Ypu7WknqqJQBSkDo0aES2uLr5"
    b"Tb/HJzdAvARBtywKfS49MEL9H0R7mfFo7bsSzBzC67A4eQ33cufMgCpvdqIlJehrjR6CQRO4FrWWrdhBRtsLhNo6gwqgnv2ojsAAHvld3hKdwwua"
    b"sMHAUpcxiCDzAbiC0alikuYS+EC8WMk8IfTpoeIKAXvwHMBJ6Qcl8s7lSVVy9ZgAaLGTyjPh6Nb6WUuK98mHW7CWHzDytWuqh4VP+FWjJVcnFj8k"
    b"Q4iB54VS2flFZ5CkiIIGKblIERKkLgp8n3/NByT3HQSYVEbzZgRY/bJAoEBBsm2xFd8sqSSLNc2RKAK7trFQid9/pVFeBARuZiqhuIGMNP4kGZgy"
    b"QEBRxfm9QoIsEAtFE3QnSxCmysmjQ/CwXkPcrxQAe3nct1BWBYReFIa1PYsrx2+0fDzjkwB+adPDzW858k7bnjplI6FQvtlaBdmAIrqfoX3Qo9yG"
    b"pU3HdipRm+yqRTsvQ6Ix0Co5/gGNVKNibkEtBI3FaLFNfSWyIqjolVohrWhNTAMZRgTAWAvxeTMFFRHX+/eF2P2kqdNZIWDicW3K6o35SBqBUoQJ"
    b"W7zyU8ujRvs0FsSx3crACG5HYwCQ8m9/rIR0dFU/SBO3A6VO2QKpkqHtFQlfstngTG0axD90jqLn0pP0E8wK3n64+OsaMnSAbn55BpXUaFxA35Wv"
    b"+g90a5O+wQr6sw7wjKQLxg7eapD1LsoTH7dQScx+mJ5ooqQ+m8o5DdbOI2swEygblwxv0LZEssImDwFIDnZ9WoZrnqU2wBi8SX4dWScmh0pZk5rX"
    b"EVz+l+SAw1E78DP3GbB1RxG/BrH9lE8qzP51FysdTzxdqfJELvmAD40ZRous/mT+hK04A1r2Gmk+AlypuJC3Y2tFRrrq+QkAeIztN02P68bOmaMy"
    b"iUJy+SG+IP2heLqU4bNd+CAHQY788i565uHdQJ+tMJWbjnZJBMsEBh35B+yRJQbr9eL49JnKHBungoC2uliy8g4OzZGrDNe6gTtSx8DZV05Knt0B"
    b"w4eQbSkc3noTFdvIiTRjAJRbKP7cDtcj7ZdrmZB6w90/HvyuqaVXE6OhMK8Dxi0vaGLmn6gva/0u+oR1aKxoxpFS++fnGDZ0Sj/qlIKQKpaz/Rn5"
    b"8Z77Pom/QQDOfGVB4N41SlDPqLsUsDcZLAD4GEYkTlsuM9rA33ZASGi9FqgozL0n1x0Ow8v8WRUaQBQt379A0Ky6zkV93KQC02vBkY47/ynxl4lY"
    b"M99izPcYetP4ITvOwzO3juxTkWTM8jHG8GzzN7Ev+sGNAf7Z0aS+MBVerceEjP4jf6T9xBY9dmS1cBtbwNiJ8B0fc9mv76h8u1ckTL5oh6Ses5zN"
    b"VPkn14kGLYHfZ91m6X0BT5aK3ZslivLHCu+iKOjkYIEcemZ529n1u0CbekIP4SUD/gHFsFaDSmFqoWAMMq62e3n6jjh42aVoX9V8T6C8vS1Eo2b2"
    b"ndOVV3icWlNZusHqYZcn7VMKI5r4l3I46yoQUTREptxbbvPieS/1cy4gjddyiWvBh7OwrSDBGOD+up9e4T7rVIwnHmXYWg7VFNpPyxVcJr5GnQx5"
    b"9UOvmkOGD3rSTLg/R4TyH0F8SEPn5+po25ins2RpZ1Gb5jVs3I/+kUJd/mifH8X5KvX+Nr2pkbGi59614aX7FYNotPoXjodFm7MeiDwJPc/5O54I"
    b"970PN3fvsfv6HteExTc5lgCYAieS8scAEN7n2x/Vbxj44e4iC9aRb0732lVWvOBaaG9HhPRnwKeOCD5MSiJrupZQX/h7LyTW1HP5kAHfhpBZtwDy"
    b"FM9HNyHiG5oOlgGVuPpikmU1TcvnXcw5Vc5AuC52XwkysRrahzkaKBR5NtWYbDkhJ11mMioQhFS90E+2a6BLRQuhlVlLy6eLErTawUjwctBsszPl"
    b"f/GWzdO03AwUfGhEbZYvmwrbW+/hTaZWNInrEcf4F9jRmV6fkQ5yGXDzW+FuMT3HY+BswTj5mze/b1aThyyK8rYYndWItQOPm8ApfIMoqWSGjtg6"
    b"P9U8t5etP9Ig5fz6cb3DRVbRLPc2ao7ocKbfW/Huz3y4xU9b8PK1KiXZ3M1ZcL4l4keC3ybHKbHbCgg8bktXz8EXkF4yDEsbAAISvUdWrCjCkW4/"
    b"zvnohkc0KIIgfie9vSk8ueiVzknalpaGJszR34Hhfx9EIP2N9eY297xD+uLg7pkCpoi30rpobe9zP5PbShmYQmeXiYsArf5+yyeKk7pGb8yu+yZh"
    b"w5UJIGDoCbgCwxoyrN2JHkKMUKYVIXTsRnY0hcWAbLe1tIw+ihdM2LhONW3ppZvLYP68VeRMH60jLyl9yLH1dIFKHCiuLVtPGRNutYIRGfAN+t+j"
    b"FUXz2YmgElXcB19whW5/ieSZGj2uN7FveoenApDb2PeoNX2ZmrWonAvhNhev6QP7FeA+XsBIJvQqKnGSBd+lrqSbME+ooCFkwCfsFJoBZmLTFDbx"
    b"QyDkucFz2jQGy7UhSB9qM/HZJUs/Nh9wZUtBXCkf6udrLpe1BgHxQ7ytcxTYdrVU257r+/W7k/7uwv1BJHZUeQOpD05MUISCnQWgvR3WBx30LwAn"
    b"9mQ5g6oAVvo6uj3oTow5eMRBbofMhqbIJiQweEEGyDr6CM7df8kCYJCfYqfyk4i91DmXBAtdIK4FncFtSvdw+fs9gZca+nNlPwPml5aJAUhn42Jx"
    b"AHxLP6mYtF39AQ+N6lrRLCgN7NhT+ixzqYtfHodCmqRT2+p6trzWQRiCMtDpyWJJtJbxTGLgHB2UkFjQ770aZEbVoNE5Y8ADZfrz7pOSZMSkt2ka"
    b"dJ+rFY4Xi6ybPZz1kizYLuwDH/xlGXzjlCihIo4cUSv3dNc4GPvYU2UIFYqPc+uppfbsNjQn1WgHfd9FkC1MAdUB/cUAMvY4e8+zbIi5ZmWY6dTC"
    b"xfmSp5Z3uPsOyvFZw2Wv6Awcc6HZPFrHrrzejnJhM5qdyE4dZTt/jqsjRm22oIQ5cY1+Kl1hZMepzAGXkEiqPP4oE2J610iKlX6K2F0XY9ygn+Zz"
    b"bxEHLleNILaVOWUWamoCmByyoyryNQohIaQW+kVO980O/bpI6v4SSY6rf9f0KBQcZjjdLp3ss0iIYIKQS/JXI0wyC6k6vlMxm7OQk1b1g8Hmcbm1"
    b"t1h9uUEgXbaqfpFhrdmavrYonWsOn1Q6VOQOcYqQnfXtZLwJz7cn3x53o/GZtIfGCbDT1xLSgq7HnG0pApMGNE0qgf80HgGFCwmiaCR21k6px2AX"
    b"mVUABn5eXTGAgCiaocYCdlx+7JpWfiYLw2N26zSjapZy2I8kyKcmPAUVX950isIbgDFSYmh5JRLRFqHGnVHKJp99ableXLTYIW/Nux5/egLMzf2r"
    b"sbvP9+kr1uIl158Op7kEqmp+ef2rzdMd/DyKZn8UlsJlj9MsStzbfkgxrh8jTIhkXTTmnonfdc9yY57t8dGNKPI7Ir9ibzSWNJXxzylPvkeFn/1D"
    b"Ytodx1yIrN9yPcapv+O+kpZzSUELnjeW1uFUz7GwdPyNarAgZkrt+aGwaaBDcffXW6/+Y4Tjul7DkKvIoZxoj5nLycyvIU/9Ogos6i0gDEMwWtHf"
    b"39O4NLnKYx8o16+vH+7I6ruXIsDhJvegyp/9Qx+vemgi4sqN8QbXHi0NqUvlajegYUNVhLvhNQCGMoAQ9qS++0QdiyE6dH1LlayQ5evDn/FXpuCb"
    b"LkboDzpUPRT1Lm3dILnt47hMdPdR025BRfXBK3ND+TN7DR7dfdSNuL01HM5hUK0+I42GRAVwGU8Q9g+gy8a2cGxX/cW1mzMuLBCkZlEEjl+Ss11E"
    b"qXQt3E92YzTnGU5/3qEgu3trUmqV27+6Q4pKi0dDdWnPSiqZ6DayNt/wKZUfocnSntfdxCrYZPG2opYILmqFT2Xkr7KLhPXKtApoBM1lxiquPJuF"
    b"yJANi25PprCHsecGHMKck7euDbf5n5i3J7qysVn6e5ZEykRmAQ4191y6lU17ZNsEuG53+MDTh0BY8ZudP8n9ar5CWMf8m2dziwvixSZwLjeu/9Yx"
    b"J+52Nly1zVLMlfkwRKyGWIv5UNKr+12tskyjIyrLL0GuZbmN+Y1JEnG5yL5GhBx8TxNMYeHd6daQnPewm8D3k93WQBwrzbAqdpWelRmanr/2mxmF"
    b"jgTLm0/WqeORaRUr/rCP+7lcEvEegNCNFP7eZdybUy/PDpw+rjGA/IBkhazTe4rGiKByKzdtOCTAI7WyUBqP0F1u4PzYmNQzWnCsjZl+qIWizcRJ"
    b"sqwMqaAdbbXjwR+iWXJXmn7KPgZRA1HQ09QjQdAhyReyn+civHsVNUsRM6JObsIRDwJT7kwyrk9L1dc2FqUDd7kF/F6EKdrAvcWg/X0mzVNe44Hn"
    b"PN3JsLc1Zx2RQb/KcLbmWUVKBh4PZHkMBLkkZWdFNK4MFFXI3X34jAXld/MjUfXhroAfi2gKrODHN2fCq/4hCF6CDWffW7234FsNaRshOEjxkK2+"
    b"RoGBVPohoaaHkwIOxBjchF9LQ8epwifm+V3xjS0k5OjcLu0g/YJbbiOjtncWWQoEyCKzqH+LKC7B+oLS1BCPE/7kCS1lPQwdKzWAI8KPqgRsCjwJ"
    b"Ny/kZwkizNKOby9cYJABu1WgJbnm0a/QTU9Ko430cs219jem488VbwDgKhJ225jjJlDKwZD8c5ENqyoTR/zeo2Hrg4GHMFHI1+TUa5PjNzNGAYKm"
    b"tuGVexRfJ2I+QERUOH2bvO9QAN99cQlHvDcjIFEYBi10H7xxXK9Jgu2G3YI87swas9SQbgSejVmP4Q5S3eEyRhjqev9CRRFnGQoiQMzgxmG/ex02"
    b"bspcasEPQMBDp0uQXILM6N5i5oIU2A+7D1Uqsr+uXwACoJEdeIOi3JsTGObz/Qqx9+2nYZD7WAcGIk6KgouZ1wgt4JcT6VWgKe/q/lZtaKoCUvfk"
    b"7t0IvXB4aT1XnKAEsmnz4rnsFzKy/FXGxSLbvIRvdcjJmPPbTxotWARV+zYaB4SEypWfnhrT07b6czTeVgsR/T1GIZ0XkMoyeEZvWScu2cJBGAWU"
    b"Vmyb1huc5C2D1+iwlVK9UlM+6fmq3CSkU/LRdqs64ebvFojnGAAueXlv3W7oidR6vitkwwBJDtEpQ+h8ViTowieL4cgM3LdN+T1o4on7VZwOrxkv"
    b"ZFohgNko93m+qfd308hL7WF3873+wu6RzjwciOk7YN6NToYrcwPySrEez0mjUkvyMaWXlxVW8g5Zy29CkyyRCn0i+KU/BiI4OSTkcdRJs25hKjZv"
    b"VCb1duiPb3yED4Wlhj+9PAmr35BAbq3yEe7C2h/svtgiIsA5/eYU0GIYJXDnIxD6kL3wmXmYidYdCJV7SQm9A3SI8XYfggGa8zK1M03CZwWCG/NC"
    b"A9Z+lWwxDAAWJUEOJACWcvYrD6IDD7bWAxIOuwgHWTwrbiiA+D2eCUNV5R9k+kbBtUe+eKiErdMFQVr7/OSgf1I1Ih5mHiJpSnvOOhzd6/xSgMYh"
    b"fn/cqpbgvGQWGfWLpgoE4H3QDPBcIo2UmX54h3YWwTH8xIZIwe9ShlOH6xrDTdfq4kf0hu+EBQBW1Jaj6ekBc8nq6bFRfCyFno9Rx/p5yPNsYVL2"
    b"0di8vqs/oZ/rxZMoaegzPWuKVJYfi5gsfrvpzbtgBVFE/cNcDMoiVMEKm82gqTL+LsMf9rKWgnWn8dZJXR46SALOMwzZkQZgwOHYdYbc23UL/Xo/"
    b"LFDdndgawrkIVeqyxPvJjTf6jsPcNjJwD2OIRc04sZLNlyx7faT9HbE0fgVgeAUMBFqwdSFfcqX7l/+0M4SbcM+IsOBPDbYOlCJhDMWh4yqb+mTH"
    b"/t5Yg8acvkQZ3B9sZ5iRx1Vxd+t2tPFGhSq+YVbw+rbsACmM/vLADs61bUx9uSBFB/iLayl6VHjk27mQm+drYblspUPX/WDvIrufo38p+cwP9uRW"
    b"djf4rTf2O5WZyYxZrgPnmstTXpfyq0MeXfnN4Ul8uJfqT9DshYHotI4QFHT/FKGAfpZcJOtb3+siyTokxZrhF4mMUAjdbKJVCsB+/bmM5W7QUDgb"
    b"SBdbi9NY6PKbIowgAb0SK52oYKF39hjrlxG6X435GQ2TuupWZIt/Z7zoPl5SXMPCGvm4Z6YH2EZdtOqHL1Fher3ui+nKfHlXB+srp7RwUcetRGfC"
    b"xpzRr6FjfBSiQ4uT31DrqNwsa8HlwNsEpxBXadnfXPUzuuus0KYG9BBrjSk9xrttsoGavXIp2t37kua1kf39aNKXF4Zbe1PSUdHP+L2DTYLuWuTG"
    b"nz3hKv0ZSD/gqVyrt0LpqQwYjHHhB0zj+n5saxSxgOLzLrXa+OWdkW2PQgqP3sTfLBUbXfJIuUXr5jYKVeAiK35cvMJcgxySHN01pYnudnjm3GkF"
    b"80kLPlW2zzWljpCdRigIyrgvyaxYlbesAcKZBP5xlNROh4H/RSZ8RHykbMeOwSIHJVKD/cr1+7Relvn9+Tm1IRqMBunZIWscYhPlUeRLUaCoky/I"
    b"WnEFD1BbtNlwPPGln8zSP6+Oji+NVzungRLlH6kg2Rh0acMOnp/EyYbOD0HeVK1lyVpqlukBUdWt8KhJavdMkoyO9IGvgCl6D5Mb0VYA3cjUSr+2"
    b"vEJC8xuQ4dxhsWZjYKhZ4PnunJszfLHcm/HunOoqr50gyrhJxhVH3l2RCB0R/lnn2kCDOObNWeTasfQLLQQfMrNHliQLW2HwK+sb4VNY9T5a82Yr"
    b"84GLQp6RmTM8mRzmyexeHM9vs86XrcLwYztVqlSfq0ofOSubafSlSgmfyWEJGryNygMUAmyvZprtU53hHo9ceFKTZbhEypSJQVfZbQA9CQ+DO7qa"
    b"onNk9iAL2qLYLoub5POJLQOjXrIT5B93S6fA27nVR+pzlvMgJ6HFX/7+cq5Ozj6ED6yZhEmbKOvoQyEFIh9KuilxgnnVRoaZJu1YPMDT54/WXYdu"
    b"uayonaVR+lD9/R29Z8h0gPrmJAAd7Y/4pmEBK02SXBHy7c7ndJqZwcyiE8IP4OnYqKtpIUvvLjVfvFKANFQ+LPflvM+x6AWwQGR4hc1uJm2r3Zk3"
    b"Os35jtF9w4YwF0XIfoy2YBxsecgdGFBjjYbrUyBjYTJElmk6kUUOF4j4z8ZtcFym/qMIhOekH6V+7Wh/42Zx/Ne/yXswO4Q4iIHKeeY7Yqp0J5LS"
    b"l6FKmrHK2RCm/FZUtkpoTdaPsFn2ofnYPFuAKqUBvMR8mkcM3FyqRICeCbvNWwlLTO9jrVrDXklkMp2w6ZfeWjvU4S66K6ov/+1usZRtdVLLvp/r"
    b"rG6HVnNkgr1EjjSuFuAF0XKh2BMlHk7COCxjHWbg3k6j/aV+m9+s7Tr13wTDDkDOSAXTxAwPzp2IN1Mv9+3VjQalojsJKHQByvdM+3sFAiOcklYu"
    b"gLrZBRpRLKgAwWUzitmwx/BRJom7svkBowDCiKGEyZVgO9TM7C7q+JI+dkI/Z52uoIEUzw07oAm8RsXwfd28PECAg7oBXk82Dp5mMGa+oK7SXtIH"
    b"MYfo50mSwAcO+YvT2fmwWlfpB0iCirVmR6pgV34wahIHbCAC+sdt3bTaf6GDpjWy/7aUTcd8kzzefUviHXu+KKye0c2t7Lf+DQNjnIFnyJUU6t00"
    b"qg/292HwPOIgamHCD96X947WA7Um8ZEskLWAJkgOpwWgytzjS49u+LDkyda4JEjnH5h522G1SRI8ij2xVwjUvAUEzOBxoPlo65fmZNvqTW/E4a8M"
    b"fSwlK8+PujiMkeSboKY8nEw2kIfk+qMFtvKL1iJo/Z4SjMeQsPgyyM6k3BWlOaZu9yB9IpsMQmYgb1swxbJeFt7V8gzkO/YzVoCl8LEb2tiu+QdY"
    b"tiEYjfEU7h/yDWcMe2bFCcVvyohzAXTucESMMNjMePnZgb3tPcIFCq2nqgIy4wDG0WkrQbcFsQtqp4PWxE6W/XeDouBwHo+ddAq/XmAATF7UiaqO"
    b"xlwZPgnwveEZcBeDS/hTSF2qJzmr0Q7zmYnbJOWToBRp2Z6JUFJYZuYJP0Ng5Pq2PNEoSZGcKHbSEDUOLMNtPIixGKuLlvKow7kneM95FGc18Yp0"
    b"0sHuOyocbRZHjYHghoWNm0qySNvj1kX3nZTMrU5G8BGWbuc5/eq/rR+u4WSvPRBQj5FM61Bq7VF6e+oj4z368Xn0sQSzicHTxqLUcd/uZ/vxe9h2"
    b"rzqGf0lDJF5v7ddgzwXuZs1Uy2rSMQ9VaROuL1VfNzL41HOp3Y23KXg6aWHYPd2iqvp34BeHa9rMOoRlVXEYH6r2Oc8vpn3foKOOOJNhI4lIEeV1"
    b"lnwqtmUQ9tuLtKXOdfbSRdNyzLhApgyK05B/c/sybNSpuit3ME+Av9mMnMR2QmNAv+WWqF7dmNqeNwktf90Lo7Xqk5iPKPohVEJvv4EK2IafmxjE"
    b"qyg8t8lCbgOT5nT7bO7ZJ8xKItE50sTgnOy6LeKmrjCOSRk9MiKiEeNbuvu+ybAuhfWDInlyAG61JX5ebYjLdGHe25K+UHj4TejO8MmXEGnFnbD1"
    b"XRkm1dqf5BMR16G2XD8euOF3njcaTai4c1Phwzpfig27Y5ceIrdq7fqqF7/EEMONt9rrSS94UcNA3tyLHjcnaOVYg+ovMsm6cv0JJntpdew274U5"
    b"76GebduJY1GkjEX8fZcXuKSQWvtfTdDJD8QhJAjza0F/s+IVWlNjMMHMpWWYyMcP+R8VEWAuDTCFOaA56SKtP8n+wSvnZsefnLwVNIu/FqODlxVv"
    b"7gsvWstoaAlwZ4KSOIx8AOqdbZ9y4mYLei2M4NtrjOuUyTy7y3Lt3wDQ0XxM4nfu84NI5jgI7wbrQ5eACGDT/dULKKG2tObJz52VHH+hjQE/CUjs"
    b"AACSgpGaDiqUPoGNhKt+wbv4s9KAe3QtJhKTd2BOvGkPGQPfg7MYPIeprvHGw/cZLgVPWnqBC5dRoUfY9d+Qng1d22JzXYPQGVZmFZsrPrv9xATE"
    b"7GcJ40pmKhqGdRJSu5N3FbkCBOwLHNyCDRDHCKKKYFy/oSJaE+09++CAeMM/2UvNQKEcNFMsSzPxr272FO9JiDMmNSBjrXdDFoajWkWnFRVOVX17"
    b"nD1sD5f9ivPTw7GLg4oU9sw4PfJRA8JMU21Fdf0vWSpJnIqirIDWl7XgpQjHj5jwMQCol+uDjri1PniJr2bc/tgwmP2U5kiiADJSYdHsdap3i/Ul"
    b"DgJ1TvhK83k23QQlG7WpYmiOrLzcSOb5XNLduV/5VL/taPtJdnx+gvLXFbu1qEdzsHz69WK7ZBvS5IUEp7JROz+rCLx2jFPujD0nt+Pi1TZ9pilK"
    b"7QfswwLYQfjxgNeMvLSSew7XoKpiwjyRRX8Sq2WjXPU2MV4QvH4UCsxgdehLQ+MSHIVbg73lUdadvL13cwkBZr6nyjHKs6y+4YqeiNCzCXinS4Dg"
    b"BWQyGg/6ZEmpNWfAbXtq+UHeE/sUAc1n5W1OKYzJSzki4XcvwmQM13iVl8jGA6TaGgJOkK/guE9o4yA05MGqYJ7ij+orI4PGf3MsrouSlbNJy+mo"
    b"9Fs+px0QtCxv3/pRo0rjGWyobIyZXtC7ApzheG7UJAhDTj4zZCEHKV33KNvl9gK6+HUcTuoyXV0RXwEZvLti65mNpjKoLGZmAojXXYu1bU1NtNDE"
    b"65cYaR5/zzEETtbHIiIfnii2nKf1v2tuo5m4TBpZNST78wpBeyapu/ulsvAZ27uGCvuLb/Zno1Nf3yIXO4zHV50fWtzByAPLqlSXLwYR3qyn9EtC"
    b"Qj5ofVdd76YC7nhNPMDiD4RqIMjP2cHw2ceLxegBz+yDzzZv//RhLUCCPRcGKayvv9JjgZ6rhRhnhf0c5vtr9+/DMTM8HkKmWHeQ2DdVHFyi0QBm"
    b"LIcgXI48Esa0KuIHgO912jU57EYGi3WzL56YGZDRJstrrmraMgz8sIxiSYGM2QsxOPCkrS6x8IvGZX97FOaf1+Rw8NPZ3+BIfSI8NliAZ5e7u1/x"
    b"5vhOLFHfzrjIWBMXZp+ninbNalOmZLwCK6W6+lA6uVWSEnsNFtSM69+ScU/tpKVeGxtP9ft+mE9HjawdOm7Gc4qo2km285b2kxV2cAOM5MRfwS5O"
    b"SWMlUTlmcmk8UJQSCAllGmhc3ZC7UHG205s/XAGPzqmK5OZd2NMjZ+qqwGaU+yNq8MU1kl2xuuBNRUKaNNdOYhHHivlhm4DLEBq/NwCla/MsDxsE"
    b"GT1TPd8IH0RW4ac0zAHDluL7iZH1B13E2daFy004M0fg8K5vv/wEkRiA5tc7zNW/cShrrvwkD+uun942OfWVLBV3S8V/fhn3AHYCOL+y7BTg/PaO"
    b"Z/ZAwjrk0Ofu8jSbj8P+Eqy9Nqf3zy8FBXxElx7o5Erp6MljrJsRjuM+tc6kxlOOOiiT8JASgH6cug/woCuR5hCH2ak4ztpdp1IvkiOmwnayePgW"
    b"usISo24lWN//ZDm+02ZXEBpVPKpOu/57A3eFrVehNr9laW04cCG4ysMgJV39sxMmeRDiJrLf+74HPUh5rJZ5vkKkIwU4fN+f9FhjBEy/174PSJbm"
    b"Znrw+SeBK1r7cBI30TMGhSj39w9h3mGMfw5hjTR6W3xKfyJlrbhhvKiHeZ13bsFZs+iw/qV2cHGhRNb5TWDq5HfJ5o8NmJD6e8wCyk1PUvnWZmZP"
    b"Xi0Tu2GJY1N5hvby9GlsiiNMag6sBpIHX7fj11vobMyIz1lpH82/lCGbFlipBffT6Ab/2KZ00arjzUWgzBgwik5cuNAGRAG+BOylRhng+yrbB5+Z"
    b"KZwluP0myeoJDv7+uobVZBqdTL6PqHDj20xAm3iXUFBnvm5RF2yI9UHuHRDhuCLCXxR2NvT88I+ZNpmsTNWHJZUGbvP8ityB9r/La7vEYsbEafnk"
    b"2Jag9dC4nDfyfW6OAh/7ePu3m+iB/DXy6hTq4peOKOrhQjzUWyjNv10Z1NBsxFrlBhg8NRY9CIUBiL3oM8mPHLdrmkByxsmhGMlU0dNOK7kD7172"
    b"dk6fjR/3MSOSCjoTI0BdxYn6ww0FtTxObjrpvF3KTcZ5RLdpdY2y+OybDILsmbATjrUHXBYqMpBBxYaKYge6AIPgGf6CgNVZJpVau116B1m+u2MF"
    b"hI2FHMM3hTIVQ53i05RIeeuPDlhuARJvlf2ks7W8baLwYHl1mK25jN9lnRqvV5bWW/phEXRhrhr49sekq9jVKotuyyfOK1Yv9MYssV3rmpvKQFRz"
    b"TTG72rtP7Zv54fCSWJcZRsv8GJs5I0XDvWUoEGNv6FpII0cjCEKhWJnrl1vPTxcD6kby6CUR18vRX1z8TgmSGY8ELMwgdXoNzO+c455k0q1TRL2z"
    b"LftPCH/jAmTXnUKTP3mHmBxUak8BbqPipC+HLMa3WUlzCEj9b7RQtDY+rfsz5NQYTEh3Ko0nh8nuSdE1la5lff5sF392IqJ9Fnt7li89g7CBHqIG"
    b"jV8dGvBfXsftgwCLlFu+Ol8WIxvVASf9/E1IOi++mLsBkt1UefxBCpeZjLBruq63Y4k4x2JwNu/Ln0ifpjfeH23hOr0qBBtz0FhVMpqsfxf4e+SX"
    b"Lv5SBlM7KA9yFvT7Aq62qBD8vP+JZOupfAyrFeY7BZxEX0CEI5m0ub70WYNzO41IQ6PZLzqBY1znjYNtYF16RUTUxStz+GqZwndGVyt/t8iaOS+o"
    b"LT74CjImColUA0A1hZJ9S6yu1naOHYBVMRGP8SxYIrYcaoC6Mr9+xqvKHECOIXhg/nCWpr4N0HYQMx/adTjeoLj30DWFH/dd6crJ8QWaNsqX5HHI"
    b"+S650jlVIYPcqfjoi1z/9Pqwmx7WImVAe+PwJxUBf2vHvc4W2dhq9HPCuB0ndodxn4cavysbr/EvprwHwXXKgngNt9WBHmS4upe5bXsHJyjZ7Fd/"
    b"sX3v+MpbEDK6PO3oJNkGKBHtX6QlfMYSB1JQrWIQ+8tFsHqF+2+Xbx/bSJ4v8/PF0GKWz2ugn2kYh9eUfFDXZxlzu4lrZaj3VWG+5XmRK581p4tI"
    b"jO9LeeX+MQx/am7PXQBC+Z1voeq9JZ8U9ivM2AL6X7mixcEuVMp+wpNMlFWsd8Vw/JhyG3z/IAodA3+fANlk1o8vnhtkaBssL1JuXqOIfgiD+Y3l"
    b"3ZP0D3fmrbQYKFutH4enI22q9EmoY7kyTlyB3WdnVziuSJvIHHyOTycpz9U+Pj8+6sH1u2SPiW5kUe7FUD1wbxisBslBcTP5bJuaKTJbzNkXm1hz"
    b"ptiWi++IUUxoVn77BH45IvTnuR+BVhobPueXqmIsbuF+QeMBZJ7GTBHw47JkzDE4eLt7cz5+k9Q3PM8c3WifPMi0hL6aX5nGk87aO4cs0BwRiDMU"
    b"lC70oczgkpOwW+m5EMct22yfLNcNZiF84c5ahsX2OQnu9s16uat3uu3Sb+A11XnwAaU2XvmD2dqS3x9L3+2PRWHMi5V9npAGEd7TEGx8uBqqv4EH"
    b"tWwUYWEhmXyBARgTCaTJDqdMxRngg4VE0TzUq837/v5mWulWDSanpaQjhg/9XikcsbhVqMaQC0Db7l1jIj0jIE4eT8+65Jzhohy9KZxF9qd1k/D0"
    b"9KQYgPu7zIco1jF98I8vVnNwaIkem1bAsh0Hq2JUtzFOiLbF47YNPs8I1dVQNj3Xn0GZz+5Ms6KvpUxQy9KPxcmlUTDE6HFVqWsaVecU9jK/JZRn"
    b"Qzr8Z5Y9DUYHnZdwsW3aic9MqYagPULK8PlxX3QOEhQ7KJfGjYDRx7PADrkVG/yApX33FZoIqNcoUt4UCuqYSQZpu8aOp2tjPeW+cEGb3rdfetC4"
    b"h/F7LJaYif7aVP0dWt1OAUTFwcKSW3QhnCjJZjn6LItlVdiy4+mNcfTZWxrTuJAbHTUbu5O1fvxHijGyFgWIUA3c2T50gT3oo22yPAkMpH208GOq"
    b"YAdn5E5PMTiv67cHvdtCADooMMsmxvMzgtCHA9OFpMgSFdAxgOGeOQlM0x4XyoaA50qlAo0OfOFUCOAJZX70WjVLDGw0JkP3elzWnsU5krnvQmo3"
    b"mY+G5/XNBPeMKXo+hlIr+K4Xi+4FUFJDHbcPVVjIfIHpeZoDy2wbqYj0rRHou7g6I+AFuzppy71ExGo4HWl0uNa6d0bkE3jsy/XFKGwfDF+fj7MQ"
    b"ZPDClI8lkkFK262THIxg1Y3bvRXuEOGv5YyQ8QUTZnaPyOjVNYnhl4Hv9yVfbsA2kPOZooaiODyfEyzsM3i1lL8cxDqY41ZM5PwmXwPHGyZLpuAN"
    b"PYHZ/Mxu2h4PhcrhfpKWJFHyZXNk6DwwcMbrfOn4UN738wCtlYR26R7vtfOLM+YZo/yt6KUk14thzQ1LrLCdB0HbS5KGkTvvfeQVOXduF45SXdt2"
    b"WCAsi6V1NKkY//nUtx2kYq0f2FE7nVRABVptdZbwwOLXAQDVKsK/qe3wBbzuhrK7KxqdxLX93Zu83rDjMDwb6EZze/E60UFURJz6dFUXRFaOmjkp"
    b"kc8HNV+q/A1LHEeL/oX3guGC8DBWT6Djhn+SnYVKZtN4ORLvjmt5s8HSYa/AVeY3qX9YsDmaSYDblDAvsZ3ZqNvJvgHDF6P3oRjJH8JcwrNzcXyr"
    b"aS1G9HWeNuf5J6Oqw1A7rE4cacuMJx3a6aP+vn2rimBmFbSqIQEnHXvjSlm6lk3kuhpSYsDumPRmQsjjSRXMbYr32aHnZimzhUMrJHv27rXGfGwi"
    b"Ld2OAbMI2ILMWQW2iCgF5SNm2lVn/nbpK6Z0/7oycM+TOw6f8KpvESgtlifgXKG1ELMx1GoqELiYPJBpHi30KVw/Rfjsov2pI2l5zYpMGemipOi7"
    b"nYFqBIOEfphTcJiisaOcUkbHAMJnFSU9W9DyOzndYgibinUP05P+E+KTkDztU5n4CjF1OUMuIq3mR0tUqzOF4ZgLT1EMcPF1wB37Muwj4PPb3M+I"
    b"/UPReSw6BEQB9IMs9LZE9N7LTu9EF1//vH0kmFvOyTCTan7hgLBSXjH9rG9VCPNs3/WnZSr0O2LALWBuSX/78/ykOFXVuTk7ZoMbjOsIKdIdjBk8"
    b"P19CU5Tu8r4h+Yf4fA7cj0TwJ3tVl0wt5GRZfiIfNNAVqCT4fNsaqMhBb20JepcXFZz2761ZWg4jxGtWG7hfVKozvDIBBBSVltWMT1/hKlPVMsgt"
    b"qFY6COM7yMih64uZbHigQzPoM5sYQxIPZhBqX2l8Oi0qYPiKX5Aa9yzdK9f/cgVUETIjtCABGiIvLqIfZ1tbx1rGAWUBYzvPJPrdcuGkZOeVexQA"
    b"m+iZbDscSEUO5dGQe6ldLGTb48yK48lP2bQw048BSYg1PN7RrOI177m7hubcP5ZL70vfpOf1s2XwC1zuA+xfFVulN4hLSSK19FnPFc3p+BFHP8lL"
    b"L3KICbiq1BbOTRMF/vNcEGdaViX5OgXQkPkd+rIJoj1Oir21uXLbMUmjoSmbKgBNLWwhgL3xdePCQAjvsLm7i8CNSbCjAXX3UZqCX/DH2W+drFgG"
    b"IhK4UF+JxLfcZiz9LK5Z6Gqfv7i5FsAQg7PgCAqlqOlGEo1YCSEp+n3TsDDe3IaZcXLWHNpVJUbF44li3lqeBv2M6H4lszeMSSRJ8RcZMP4bA/EG"
    b"K+tuis0n9GlNYqT260YwEKEspsNAGFy3BcHDCAVW1RzMxomuk0XWugAtfSLEic+MHJhh+/a28JI4GI0Y8GeKhb640IeCl7TZhzSkn8j2x8kfmvdi"
    b"MrVsHtbcBjsdPofrfTlroJeQy8Gfc/EOWvOQh9biWNfupA4AwUv/E0SUPHt6IPjVJERkGCJJB8b+uNC/Sfod348FilKRgDL/gWLW7zPqZ40Wotwl"
    b"EYD7oSxi17n7/0YDYdaxfAsO6XTHHP1Qmuf9eFtSDXZx9tPzgsC61H1JRVZzoE+dtD3zFmbn5/t0dZ7BZZjjC487wKWeLuyp6X+GWQqlkmCS9UrK"
    b"0ChpkfjotgAqrIp+tcp5oDRAMTE4Ya5xzxTvJWIymVQALaqCk0o1Y+0i62mGrinJhOHSNzV+00GUe2V4JvnARBL4cnCtc7wyTlJWGjK/b4L5Yorj"
    b"pCuV2C22QV3eol/qnOs0bXdYMptO+QLPralaenEfO/h/ZmLXa4fQY6eqJx1d3cWGugjvr1BIKT2rQT7hk8/V1Am/mCEBHjByKm5fyAs2Az1ZnY+D"
    b"rX2NXNSbBg3vOAHLhBJFN3kIF6tuzIJv3U3oJVg0kzNcxHErEckwsbBAMHgE2bYuVtAsf5DzySJTE0axmxe157gL3jXT11oecD/9OBi+t9fTT2ap"
    b"N0n4eTx7AwPM/VRQO/gOe+1asJhpgauVHGsJomNz8FZHgKdcsgEqouw7n+xNulQXnGPczKtbTpb2Ci+lt+cVpxRGsdZNJJ3Sf4LedBjjQ/rXvoqt"
    b"rkWbnH5sF68zZK0P6hImACP/r6d8umj2Xq+F2/73CW9yt+XHns+60kPxdqok7wgMv2oAmtRW3XTttyf3OxqfCB3K9lXan42x29yQSdlmheRDIczB"
    b"ANxybtU0MPdNYmMTmx2oERg+TLmXVd5NiSAo4IkwK2sQz8KLP7SIcNNMqWLHpZBtliQdhpCnxIzTsSHWcmvOfLxwkzBloOXjTpCvPYc9HjuOV/eX"
    b"fcGflLkheTDhlaga0KAcuTSGh+Kh5I3+zxG4hx4fmEaTevNLPqpURoISHSPgDNzWrwn3JryXLSPhLw0YYDAoDR+BM2y/wZySg94LK3mlPoCrFqeM"
    b"MEziF41mn2ZHP2g/Wgr7T9x6mpMEaFhRhT6RY1vg86c0eul07OghY7b63dWrKH2xV3VFTJzBj3wCq3q9A6cuGuep3MG38db+xdb1Unu+SGcXIOUn"
    b"T/u9p3aCQtt5NEeUziU6FScvIfYBJMwCe9kUh02cgSaUsMG3JPX69gH4xvPFgLpAdSOUqc53qVZgVatQ7075FXtk9jmLjTi6EdBjopSWq4oqqgQ3"
    b"HKxCrSxXsqBU5EvhaB/5u/FLHLfo0SigvHpHJOEgMouWpmCz233oLmYqctua23uXz/n4IFDithK7ftnExBqc3RInFoagUGslpFFknh2NvMiRjD8k"
    b"8fz+V734VeBoiYMTy7svtlYlF0F5jA0a1mp6SuJngMZvi0FB8Ur2QSE8SLBFRcQoOKGOYdvb3MqnYE4ySaQybL1E+6SCkQxp2Qttw4ukIxyojXP5"
    b"hnnBGA/upNH0iH73eg1HL4N3JauOM3MmUT8WgSyJJ6JFn175Ag1ycHMqGLPoPAMWaxdKnJcIo6mwOmpbLEXjoo24W4npOv/fn6IdKqnLfioM8giX"
    b"JLKbKIu+AgI2b15kLPSgGar0gSk+ogUli7/SHIRQOxN+J69tIk8OgOfQlMrcZau2r8w8x/dSqnIBb0E9Sz4fS+coZH2yx2QNKTKSsqcJZ09wYTWR"
    b"3lgFxBYRx0oUugfzrwHvx5HDRLgDvw4MSUmtR7nZFDbGhdMP35ilha8e4ncIqgr2feERkKnfbv8gR5jGMJy3Ap7LXfkhFo/S8+akWwq5q51un+F4"
    b"qxi2TMS3hodmHaaQ2wuXQLTVLBcQrq2gIa5jCZEF++TB+JipBnT0QgxcFqjB+8G7WAET9nhw7kzsNvDVnNgDcL0Ad0aL+25ivkVVFt/7wBOo/uz9"
    b"k33BZ13rTgAi3jtINSraAS0H5yGaXRmBsYyzcbQgBIBRZCW7IURU1PpUqanY2NidhClgUE8WSJbB9TkOQHLiG7iVv982pWl6eCtsYjxNKBjutYNJ"
    b"++TgTbSBqjmEQ8+khGZ45ASOws+AmjJFShNHpxk8ViFJx021WSLRNFyQNjVs1bY9zzOj+rGc24nKRJBSgNj9v3Pa9Tu7B6cP9yBBY4gO9gHzMpBe"
    b"hhEZGadkGXN5o4Fkf9a2Uj9+HeNxj2h2Tst0m3M3nx/M2+mvs+3Ot/vvNf96DHALhe/TzckN3c8/hF5/+wIm5Y3uYyQoOMcq+/oNg4fznyvIkQSf"
    b"tsNXErq3fdIyUctKd3Ah0y3ibA/kRonurnj7gIzhMtfcHGodHw2GWV8Gpj78ZWjMdvmlnfzqK2TlTdov7bq4HJOFa61xFRyHL+kGsSlodaIHlg4o"
    b"4YN3Uls82rd42GDDLw3Wc4Ivh/R4oaXhNH+RAz5rE383HbdOoBaA+6+ENMcz7dqIlOH/grMRgp4p7WVRVdRvloJEBIY2aBXeR7j5PuTltrXe35Ln"
    b"y6brWmKZkuPqVpKFD8SK92tZCI7MWtzct1QJIOJIsinaSt6suCCGwrUI0KKes6zZ6um8BJARTDV/AI62yEhWaz69WEm2GZaVmZo1Vn8JV6t+GYVd"
    b"lEyirdUMZluFRKCRVbchbsw6/neWlZv790OvzDobFAc/ou+7W68DLA9kQjXW2FI+ds+J4J1SF9LfjKMkStOEzWMwK830YcMNPCC99ZbTv0FJaPbq"
    b"8/I8zDvpvAB09WIZs/2jyKq1ru6IjvzvFyoG4Mv0UxFr7GUBJvGNuans5fr8G0rbHf5kWZt8Ex0Sq/V/N9bYLJNmDc3vDM0JNSMr9ezzb4PwGXvj"
    b"xl+EMR92etwf2Ggf0jHP+HHC2wNjDU92WGuZBHkHw4bLsc9G1KmrrK6AHECXwrg9JSHTiMxo8b2aFWeE6eQcjscq4PL/l70jaHZe6ee5Luag9fND"
    b"K3uiVpan/g6js8Oi/uy3alJWE5f0ApZ+vG3/e1t3UIt4HxAtgQNq04/x2K5BD8XgfLkyj0CvZ5Q2eL7OkjQrZbtgfhfqjE7497FQjWp+uCVIkZzJ"
    b"5e9s4MsSy7WCgzrYO2t9zQfGkjWt8ZVj2ZtuEdbiDKNffzMjSSeZeUAQC0RQIxFNlEXMj+rDhWS67GEicUUAp/bKATKTdhm3Q6ZprDM8akFYIrXN"
    b"JGLhIzhvVe84FGz0A5XZnsKxTIF66DL6UOK+f/3mbeU5zz6VQyFqWh6Q1kIrFVefE5VGsmaqxpm4Z9TBSMEGEuZ1EiKFQa63I5J+dXClfMHoYjIe"
    b"YlabTVUM7WbLxQ790pXpNRt/Uid2/HaUqEsF43fMP0Seg7qoBkg1W6v/pUquqepSV4uLHmsz16SPWEZ6/oQEg7bUqBhKur+qMYSt82lxLbl7CkoL"
    b"bWmrbLOGUyXPAeubsQh/4rKuKJdLYLyjdRHaLOwPR7tBk6u7mI373TyHGB0BBEm0zGdiSGYAyw4lX56XSsV43GgbDZJv2lVBJHh/mgLAceKJ7xzR"
    b"4Z28bsgXR5HfFy1AOpc0zt23QrYcWR49LDopBySo+Lx7ii+Y+KSS/qwNUrKMGC8MZuJppn21R6D7Y1VeZBsVE1YPSKlJRWpb1ZAx8K0HqIJofxqn"
    b"r2BiUtU5oVtCWu1YhofpQtARiGoRyn171bV0bYa2bNyN5Ql+h2ANZQWitlIy2d2ezUNKUh+6eC/mebXIG2YKwsAmd6mraYrftJS2jAlA86YMZ1Uj"
    b"wZbZD2M79SWKzRbgQ4gevFsL7wGxcX0bPvBBT9h3aeLikPKhDbvNRaA+m+5WtJrMZ899qx22A0HnU4jc8XmP0MhduNjhomMCKVH4Pmi6cjw7oeh5"
    b"9jT5c/rfRVuGUGWQ5Nuk43P3nlZ7woJqu6jVVJbdwLKm2nlHhvpNbHY7pdkn1YNz0MMR45vfRdDnfnf55Yg9fxkZ5t+hLcim2z61Cyb4N6IO3ONp"
    b"rzoZ0twq4XICBuzP/uuDbXeRE3qS00mCFc1uAGcKFgM2YWudZ5x/XPFkvavnlBy4bZPuAPexDMo/DLyQZerDbLFiKrk/mq6t9f7lsey3UNUdgecV"
    b"mBMGRnGzFuHfV1Ko2yW2ALzc/sUYypsEC+Qwed5WISjqqDSChdZ4LYANC6E+LGTrTcZ6kuYE4jhqK++ByV0xSiVter6+QZQI20f13KPZthjdT/Xq"
    b"zC8Xb8jQxC/LyJyMJNnmHLCONajW46hpCNzigTuPjbGSu+vNsNxSyHmxoc1HkNzaux53XqOTIx/tQECLJdBL58NWDl4ABzL6sz5v07S/cGjAK/Qb"
    b"Z2wErLzJpYwvb2CgVKzhxnZBgfhr2d76mNZJAuJvZDGt4PkW4TUiW35bqzKVo9Q957bVPAnk3FLNue/YuHXjT69xKqjm1GmOei6EbmbMYUTEL9v8"
    b"uJRlmrKbDeau31b21DRt4fxhBzacru6mRcW3K+Huo7ThwQtRO8koq+pKYLdx6SinaRlWzbEJ4VzSc2fsO5gK5fHWAAUzFfAM4lQN0fOKAAKDVpPe"
    b"19fdvNM847WcuyQbUBH2HHekFFCaXn/7MmfK8xIngojIoNnniMdpcF9KW/CNX8iPx2Epu2bNfnZ5+Z+92tk5BtfuqIqv3rilynGDdtb5fH7NuifL"
    b"jnU1NxrXARyWIDO7R8dt2xk+PZRE6wlCJCffckIeBADi+/QTqS/UBpFWlX3bfTEnHo/M306V4HvP5/Lon5Yz/dX4dvY+ItfA97WQ2yHYFuwHu+/Q"
    b"m+a6NNKiSSbLD5jMHjMNRsqwv5FIpd7q9K2Se/3r9jIlnNUhxCw63rlJe2kBfmLoIq+2zbXuLQsHnsjaCemMhtyNTJccYA3YUZCJBQSI+dWlNKb6"
    b"a+5ZKSqihYiQVRZN7ghwX+hlQ9cHKw8OpdlAA2EauGteYpzyajvXXGr2bj1+zUSDFK2Kt1ZkG/b4kx8QvjK89nJge/NznqqFeIzp9Dr/KD2K+1ZG"
    b"oEe5fL7xfDfnh+gmrvmaO/m1/KTWgoSL79Da8Ahky8hA8TlINIxSxpGEs//XnmLDykbHmO2Qa369nDKmJGSU+7TuKw2gXwNWuEUjy07zlergJGPY"
    b"5ducK+DD+tUBFXi/1TIjgBTj2LGrNxK4YHMcFvaaNLeQIGk4gFIdY2R0AT1p43rw6fhWG/XzjQEDczv8SIDUF+KnFTYH+cS1cZTB6ztMiOs2F4Iu"
    b"0GcMVcZ0rBBB98t9N7kDkIUywQBFfYtoQNbagaxfN8W1XlyNm4ZLJgBJLzaHQ1xhgkBjPsuLCPwIlrgFq1x0wjwbyas0VoDfRI+SYCFIjMtAQpsk"
    b"oc1BYs/Yl6dxyMnu+/7d2N1Ybl/sI+A2gvv3ybvhwbMnxvBDjxlX7fq3jSCM3KJLtZNSQvW/XFqS69VNTr/tzhp2g2jpJWuB0wsLZhnl4VaFNh1R"
    b"pANXs/98UjHdW+stzX3LIvHK/I+kLcaQxZmQoZuVmGfLPWfNp/4ANQi/XWA75oagWHfeICz6oO0hGB59YSn4pBBA+sIUPeQj1z7gbPkXNXqSY7K2"
    b"aNEs4U/2JdsVDE7KdDgjdYkYifOQ93mivePNoOJrtr0GT22gmMT84O/gOwfvjX065SMObDKfzPcKAa3AdHhjbeRUj8Kgb7yewO8XXPI8o3HbpVG1"
    b"FQ5Eb0E81HYzghJuztbKtVOj6k4qgr6LISi1SV7ikJaMGAG8HKZQtArcbQtS8sjkIjkD/KujSEUSLVJEv+fBhJf35FCDlx2Ii3HTZra5ek5z2XmS"
    b"+9lYYiJtiNzcr4QfXgthVqpmB+hFsxiqWg8gmNwLAYrpRouguFEPl6ig4duHAIALAYEVX0i0zJdZ0/ynuISfipvHlGYsGXAtw5P46EZ6PbNUbDsd"
    b"2psGeeQ1jtj9nfrMJGd212btbl1ONlItXr6Z+coW6uir17e7O7r9qK8xOh1Fjbe+brcH8oTPrppK60SNYRxaBDcneVU44mTn8UVR+Rr4xaCGl0O+"
    b"lhOOiejf9DOdjydUaWLL+qvxs6U7b5sJk/Ao4Az+8fzKqiJt+pjEoZ6bnx89fEvRK2mSMe55STJLH+4Dffd85OduBTKMqx3ziMzq8M0ifVW8XGZk"
    b"aPXSije+EZb8sGWFbxFg5XPIGAVDv5sXncRTIuANlo1qMFNFDbO8VtNaM93XDlhLKr4rXL3Wvszyh7B7WGQz33kmAkmVQ6xGtTJrg0h0Q/71mkKi"
    b"IdAgwmS124LlvdgwlqlUQDoh3VRqIgDKiaZDgboY4VR4fpc2dt7LyAwLS1HXsvHhVh753JGjGwS3Z11g+VU5BPWLYDLxqWwcaZ6DyuhOBiz1Iczj"
    b"9sErNlU0a3g9ZqWKNqkJYMrb3zD0aNF0cPLjLQAxiobqt1aBWsp/FigwEANBjp4RZOHaDHSaxBlasjYbC3Pa+8eFRlSHjW/KFL5NYBZqsw0MUs8o"
    b"PeoQaKT+avg+g4/tcQS/RCB2XAQrtOVBl5NW1ocLsbf5BRt6pZzRQta3DLGOi1xlqP0vuXZoxrwFVLTlw0rcxSEgGCnwXvpmKDxoT5t9j1VBn9NA"
    b"QY0UjonTmWNuWS2+uGycIhEag7dkT2hET0XkIIoHvYGcilMhhwX1Ac7UEkDaVnOzMiRlhBRSkSTgGNTsgU5hWtAGKZFXu9dF++rlQ0WRlNnXz2b1"
    b"NwHRnZ/FW/hfUnbWfq1oa4BqQGd7AROkdKXKSh9YJWPSMUCjtNLMSOaPGb+tg19O1aj7oqlHAM02IQo2USjIc5PEOgDszV0Tgq294Cv0LyYYxG4F"
    b"DOMzoPZ0grWz9an0HklUjpt5a/nthK8Cl6jquDK+ZhhMG8iMhIc2rBHaAqNIMVpNf0+35X8b1HSdn+zhIBF7WLD0AN6rFTRfkK/NTQ+XL8jITy5+"
    b"ldDVrFbucSSp2qzfYs0+O2NW2nXJxyiyKulrLXj8/Ynt94w07quwetohLtqF3+97pUo/e8RG1xpBgr9prToh+MqyJf38TuXn+SCoD2ZywpU0EvNS"
    b"LytyXlu2ypiY4NJleAglH+m0ha+j8Fxtnj9z++TU+lVJ0+XX3+83K3L5njXlSEE6k4GpDeSDTJCut3XXm3DL9BcuBOIMumkc/kawp3dh+g2TG052"
    b"6nC2qNyc9MCshaY+XMPVIruoSuKDr5DcHImb5Gvn2nFewOgc8ErmbmnWRwWbDDnTQ9xwuSAGuYMg4Tn3q3a4BcDF59o0dW+fx0iPoVmbTozlD4hf"
    b"wwt/i4BNmGcfFEi4ZNpbvvg7x6iiAXWalVBERHZOGQh+zi1+b4fiofssNo1dsbKQiCeg5YHruhww8omTx6CHntwcjnA3i8Ho5nPa8ZTeYEw+wKp2"
    b"mJBNjEAdszqV6AmhdnUAIsTzRZAaWTWj/HipGsEDU73tJK/5BPH1qQ28GTr8C7cqNReJ0pG69VupRfgY9X9up5begRgGY65YQ/eSilR781boH7Hg"
    b"FzEkYHvvvpU7I79IMHvnqnaDF+X4KqZd912Y/mR5NpiujhJZTKSTJURkABi+MIx+teCW7H6mDzrLq+jIRL5TYvmBnxm8C4N1znDA7tA3SqgySBfe"
    b"vyMj4iiifc4S481gGK3isX+9B8O+S9GpDLNUEoVvAuQfhq3aXH/Py7BpB3VvIoblhn/ZJWmrvvlym7m79s4nlGW1hxgr36AjgQDk9bN28bbWfZqG"
    b"OrNqbHfIhCLn0niSh3ggeQFFTFdvqHt7re3Kch62VYvSwaPQDr1Rl4Qw3AzFX6MiGOYwGVMFXkVLkzSzANiXP2jdKO1GfgHF1mPEDDOrYukfiVPs"
    b"SM25DCto3NxIz5rdhb5u5QjMWxbn/PYoFF+jRF7yTF8STfRhOPp1S2m97gWfokhQyI5ZyW9kUFD6fbuHJD5HzF5RHqnSKk3lMQwx8HxTaOjNas2U"
    b"n8Bijs6Qro96uvlZNfMSQSGORAL5fxI7hgoF0Lji6ctorFbEoS5PeJOd0rJyXn8U4eRfMOT6O1R0WpD7qDi4FP66VxQ12MktLKIP4SgX4tXM3nYq"
    b"iGL4OluLIJobv22bJVgNHLevwEcQ4B7UzCN82EyZUQE3p1LKonOzoZcy9tvdXfLraFKYkoEX9PwPOZEdmd7+v18R+PwKtbr3pF++M1JnnfIlZBa+"
    b"5bn61R3Bm+Sk9QgPpto9U1ONmDvSf3I8/TySefCfoLDnCeGB+WYCepA4T7RVHfuYcDk+cEl9b8Jmko5HAqbehA6ECwOW0Sft2t/HrOY20n6x6VDy"
    b"WIfTzp9m/0yY+j3iIN9dKwqbyWbzoyS4uxAufDiLwb9loat3iw3rUMZHVhw9i2fIr064cdnFB1cnnGsB8ntEveRIPfLQwpfs9zyVTyai2y1FFiJR"
    b"YnA7/gRChgDx3+wyrpcgsqVkzrgU09CwbH8fsPh4jC4sT2ubj0jO68jzhlvZjf0THXsGJRIkSneWwi+3wl+HdG/BMSud5UKvjr8b9+reou4Irnnj"
    b"VHy/Ipab3OR6WP5W7vAg+i7gTBAMYvb0kuDhL04pTc3KhR6ujaeQxqg490H/9YqnJdSM/c+UFwvdzfLl8r5PwCbHymD9zMPE2B/85M+W+MK6lXET"
    b"zqDabyvZzA4ulvYndicsk1rejF9jvN4V0/l4AiJ0iFNAHLLE7yFTHLQxD5KZZAmqQ6//E6Akq3YfSEphDjzNdHxxf4QRFmI14liIbw9Dnhn++pIK"
    b"0cjDMI6eJyPxzYEKfqDOTy+zkP5K78RZfj4icAB4/Gz8+HyoTzosSqyNcS+Gjr967PfD+UGI3MQRGOjzHNGlgZmLIdFlLrCQNyVp/T/iP2+PHAlm"
    b"WV6RSkGa/VuwxJ5gJ1uH3/Mjr5kreuHrbagz0ryvxGN1WzufCzDV5U2YJJCsPRCDp0OKbF7m4ptQFjulcQLtZEqdjXeDSIeP4JLIvUr/il64qSyG"
    b"OF7/9W0E/z6/U2JDy944hSxAPzCFR5he0Q2LzeowlNCvLUIP9z4QkEnymbyv+Epy2vdXkm8SQF6qWIlaP7oDys2pDRWdIJdactm0ar+bNVaM9TRC"
    b"Ejl4EXI+euIIykroeFVRpuUKqVMK7vxoDe62ajvz3BQbvPuCxzfPcHZS9KEKt6KEU9yJckwdb/554RAS0YmjDkxn4K4M48ZP9YaXXYsrRXUGdqG1"
    b"bhUvay5bpwX3F8iAl1QSujk2IEFe80VufeAA1xswMQQF/PUADPyDEIYQ+yPsLjhtWV3Wz8mqvYTv30+Xy95VyIKJFXy7VO1LHOV0/OqnSIqKV5aF"
    b"2gJXzz4ttOZJU+d+M2ZbVzmdlRBTYpT7NTUwcsboXKzxmMIQtcYcCxjR/lvExo5n4xgUI3P2zVJDxE1RlciE1IPWfinfpjl/nNDStypikzcfd84m"
    b"1Oenm0ZLksS2uMt4SPq3+hJ1f77EDi2NP3aq2D8qBkAya+Q0cac0t6JlB3u5MUcdMnWeWwnngzh8wgThjFhI/WlEVmw7zIM+4eGpiZNcJHGaqK1r"
    b"CVPjFN/9XODKWYkZXUumQgM2UvRWUSnlgKqy3XHJUqm3vY/6a33CMpgk+L7xENeY3w+A8FqcUH+Wii5jBpE9d5oDcjzThzI4G0+wjWex/KnUqRkP"
    b"BSh/7CfGTIvphqNgWUA4u0EJVRKe2dOFDGkjwHFOeTynbz1hybIHzlH1/etLbqkcN3EVeD+zvX00RnubGRVzMpEcbXosVIwym6jf54OlHQT8ODh7"
    b"ib/eN5GrjEMCIdNCijZpTK476NigseWxjs3WSG7y0JZRjnOFosR6KiOnJMCz058zGvV5xvSUUYo+0m6qK+7eQGGlnYGwf+wgy9U5aQg8ysciVFdF"
    b"KSItJpUtC+o1dyb1lsTNlTQ1P230B3QeHEsdXeshWT8mkdrTTpEdGUcsQuII9u1YNhJhZs546UM8d+OXzWlEaabh/vY1m4VljH4OpDeftJFps+tK"
    b"6/r5uD14MIp3la9Q3yHkzNr/nwZjiqabT9z+48QISndn7Jkz+470J6/Kqmbu6sOaa/uLMKyWulzb3IFDvzzaKy18/YggTSUw0yEGvVY93K4pX/Lq"
    b"rcGtHsT81ODTVe2Hrus7BBYHuB9Wuh9LShlEx9JcqCBD5uipiOnLM5tVPRqK5rneZDYDDpxyXqjDLtiUzAPeM/Qp0YrsFgsPb7daqI1asxc/pa6q"
    b"H4QF8+J1n0sKNdq7ldMVvEDIhQ/wFBFB6qdKSzVYCav9SZT7GxLYoVFZEZsQM/I7oLcd8UOUK1wBUKuXe7DnRvDF4ACuID/zWNK5hkDs+I2vtwtd"
    b"7O+wX4aPKamcGz7anWFDMbrcmrFh+Wag72zO2Ld7kFbti6xSqZ2ShH2yQ43sEeAnBinsPsJC6fyec8FbE6iXgfz7qMQzHFNVnHk9B6jf17jeMZW9"
    b"VWuQ+KYYDJqgb4wfklUke9cFgv3Zp9+F5S1U2m8k103FAijxrTzFCTqRiosP4fgIa6mbbmHNfL+2z8bsDUm3fQQUczzaAuzTK9LeT3s7ANCkWxrA"
    b"o2XvT3qUHyskYFJnrTeBsLMgQwD8ea+f7vL19D+VCCizZWOQw+L68527bv+tNkUrpDtny9FDBC7gXAvtglkj7Yr99GnLvYtah8C8ApSFoH533Bqy"
    b"RNNI15PDuDOGtaYq5cDmA+PeNE2iSvkXrEX8PBb5LV+MjC9RxQta8oLHijrAdROUJPJNuct1Ogd/7B8JDGYKB+7Wyuk8TkMrkpkqSEOWWtkFIglR"
    b"p5fIhfZhDSXS4PNuzSdtkMzEljmXV60RH27xzCd5ssEPPb2nGo9dzJN870Z0MJXMF5aU3VuxNyvwKcNbrTYFGvo4nVxYEUD5dV9XY6vB19Y42ZGU"
    b"6Wd9BLjmi0elFco3m2n6wBOHp+OWUMC+c/BG2GIrpW8H0x2j1EGB7NMt61yDeJlwatkSiMsVhjUqEkrHNegVfJB1qPl+dRaZWOz2+BmF8DmCXJit"
    b"gAeSX1beLhmNnRvzKh4C+8agp02kz4CiSzRVRtCj8N4a8d2OADFAeeQVyiqEjyz2PLeev73uJM3kHq9tGtfIsl+Kt5KmLDC620uBEQn2gzKVCHUU"
    b"2PsQRxVWsUh2EjKTA3JJOnmtner9VMCi8wGXjrk39POslsGohnT13IV67KMsQeSeUZ0SERV8Jp6Uqivhdep7LIy2Yfenop5ZBHUli+pPj7u8PtGG"
    b"ihv3YQjwrEk9t0z0N2pBbIhvxBlcNNloUkS9hfLvdNahz1mYaYHz2UPD75cGggACmNp9SWUJgYwKyVloi7l9q6oRMHbyK0uX/wlbtPxCt5QE3PhO"
    b"/eNim/E6E5k3YlPiBPpUMPk/z740VkLXfkv4qa9HLVeuktd+GVkgQMlqycnv0z5vWtmAvl3tNzow3QRf0jgGKPvvfJJa/CIE1dH8qh2AV/iG9Gz+"
    b"yH7ZFF04a4zU0R2T14N7dQRE5qoXByFfbV51D/N4IfQ33r9H6wkq84ztLlJEg+GWfBU1ioUnlkHm1eJH5QtFVDenp4tYcOLeSE4C6YTHMr4NrG3+"
    b"ctTP7a9LkYXhpqJee7oy/UzQryXLjr00MXc0WaRQSsY+9gcd0zsjwx8hUhkIaTVLLntMGZLiq+s+5aYKoOdQu5Bn1usZbXBkPy+2XQ1M8sifrN/T"
    b"0e+izsy061g4sN942Yl7KSHZ+EXVthM6b9d3uG9jBawBI0blzykjmimdJO7PWT2d6dGHy6DypkhAq0WpfH5I0owFazd4FYtWkxm7ccabPzHL7zpL"
    b"lnRmSLVziffURG6ucY9Tb8EWbtp++I4fDL9wrS/1mUC3nbz5icok7fmJtz+jx0G54w7T19XOIW8ImHq47pdXtPqcenuumMQl0eoOkoPqTCdWTfZr"
    b"+atlGPqQgMF7v1W70CQKGDJ4i0v16MzdBtgrlh8qa0CbV1jrejkGILBLJMORdDdssbnc1lfXdITZED0a3pO9bzinARm6R5j4YTXfxQ8Tz+bEPpOL"
    b"h6cfNkMQDdzfPXq+zQSeC3ioqzbXTeIAiQKinwroKmYgNErvaBlkSMw46rfErGXnp9BrpzGGChQEiqBR3qtnVWuzc6H2GzZXMGjvfy7GUOyqzTnc"
    b"wnhg4YvW6tJYFCeZzBKUhgxqUiXXl5fajQq79hMipXD0V/lmhEel4EOez9mYJgu8uefTRg/cB15pN6tJjMLhZSTRN5H4Gp8MNRTb0mqk0HswpZdQ"
    b"nhrZzu3JCORfvne4YEY0gFyy48RM3PvQ4O3gPNhj5DyxIUkJVYlV8aDN05nT0vT/5wwG02eUOiIAiuLBaPWT5pGp0tD6A+mpeTtj9+kjMKjUdHVM"
    b"/swIoKgVVJzvy4IfKbGJNS5eg8ExvCY5mbPAG+FH63ombV55Z2Z1xXc6n2bD3HjdQhiEKDg2EVKK0zoCegS/imIpYXqp1tniDEMCbM3LEA5tbPyR"
    b"Gw2GHP4q6PW68DgqM0hw3upi48RWuRxDSjgzVaujKVkWgz75k0gNwrKTtutVN/PDlwC9SDNdlLO91WHSUHhwE/rq0hJa4hWXdLrsiaQwYJkRYcMy"
    b"nBXOb9OscHFA3hHXWnfi9e8VKG5/Xj4qwhD4YH5KPhG0Jzzq0DvVL9V/vk7r1pTtwLs7AMYJ28rN7CysurVXjnWfGVw6/bT0h0ksq0//K/fYM5Gt"
    b"O7SXuh9PJ5ZowG0qSO39L41dZjlcK1WpsLKywVzd+LUsL+JFI6DrrpFpArjuMsxnJyEHcAvHCYkOY3HVaeT/zbfAmmpmoQpO40QeLWu54SOhPxdc"
    b"jAHGfx+vaQeBHo842rqGqreyO4aY/81LfoAGhwDdyWPXTnOjcw4PggY/J6CF58NqaA60DPV2HZuUKan7VMcXyiEUNWKlDMMbXCPxYZJtxPtc4ywe"
    b"y/XUZS1sFV+6b0PicAxnEUVE8FR3Svy3VZCTkhKPRrTYd0yYoY4QUl9M15Bx8TIHS3FEaSbW2UaW4/asI60pTEzVEgFSgAQ/G8O5iBk20fSkT3WS"
    b"kZgkCZXQOc8EBYMu4gyOeEaUc+q99/4azw/XKDnhSJ8AB+L1zkwAZccCV0U9yq+FG1ub4hWZIIbqXFb1kDIdQ+bmKsfqyYxY5qo2ueXwp6s+dQIl"
    b"kX11mfsJZUNKaLWgm6LCrU4b4PqhN61ft6OpeVzhoqBQomg+dvK+szWlVUJg3xOJbZ0Cku/tugsIv23j3Fc0T0tFhkVBii6UBFDZnlGUXKljrvdG"
    b"Wm6cztoBesuzbEKLXIwv8UkeESWVR+6Ey8SsqjSm/C3O4nvVsyX+LsRLSYs4iplorc9R29cPqD4hppkOIQElKOEjWyGn8D0TTOwHzSnRvbbOy4Yr"
    b"xRscCsjIY0kMEJZ1U9q/1vZkFed8+A1lfXQ7q9xToMJZ4HDklfS7aZjoxykixW99YaPurqG2i1PwVJxUhwUTP/Pa/qZTU6UBR0rt7z3P/jdJ1f5S"
    b"snOShdBq41tMRxOe9kmUz0uif4iTbVxreRiwOlMzeBwWIEhI6ziONLzwYbAlMyO0bzmZJcCCzAixaf28OxAGNYHh6VC99+EpCxPzgoqEeSWQJJXd"
    b"H+IsTsaBxI9Nwndm5UiNCAuInrHI27wgzS1HPXnO7ZbIl0MnUz8uVaW50VLDrJLr5EA/e42ue0kto/9KtDiRUNHvw+iDukYjvW0TYPLgyEaNBX/3"
    b"HMkN5bpyOR8/g4csxf9k47Z2GUjvKc4yJN2MS0uKp/Pq7+x353YYodt8hj2vS+n8fBuzLPgLXSUVh6YpytQDGYVVH7vhg3DQjgAQktQJyEwj+ryx"
    b"91mlzH9VncFyXr+tvIjqqzmuU4Xi5sFpimVMOIeykHfGmLeEIbzW8nedQW6zZTjVMbJ9bYGNKCkecn+mnFfFgiZosrtVirL73+Obz1nR3W6IlzJZ"
    b"EEcPNCN9WjBGxnQRRNmKJZaXlEBWrxNTileFYRyRe3VcXT60clJInJXAjVS4MReYXJRH6VV4G0nYxOCbc0p06FlKramvUDLTfE4Cjd6m7MudhWaN"
    b"Q6UM67kvd13lpONUxkJySEm9A4kpW7Pi+fEhGFiENVbs58P9QtuYdr/TKvpavZgV9w1u+nNqGsQb7ssZR/mNPa266lUZx42MC66MEgCivr5aXmP6"
    b"tj4a2Y3b39KhkXyFiL63joWlGky61H8Wh5cPKf8MliaUG9HclMiBckSBd2TpfYbgxi6266hh68ACESZ40C+INfJOPjNOPbdKfhPimiJq+t/fSDmR"
    b"3n3W4lFGvcT5GJLnsegz7sk/MpgIyqO6Q/f4SIh8lpU7WFOOMqsSjc4g8/aBLkwwkLZLUkgZK+Xs1q3ZBeV7FN/NRyETZkOAbxWcrpaZ02VaFEF4"
    b"UP+FrPbeUjU936ez+K/qYKz1Y3o++WidMqleQYo0ziCaf/ETgZWZV5z8+cMSRBBen09Mwo1QN2IzsAwGflyIvTDlXatX5CliOgTHg8E+cEKP9f+E"
    b"gFDmq/tbjDCOf0KtjdPS5TH1FilhDh66WBHDDSXb975vKJrajc72kjws7/IwtReKy6O2sK4+G2ubrQQVJrlv0mLop0Eicw268HTVWss7UIpx0VlT"
    b"YFHR4rM1nw41zZgyLWmaSE+C7+YSaFWxJpxm+fW93ibCqWShzeXB6F6pCDXrnDKj0G49nqAuXFkdpSYMAW/JBuk6T3N1nSXYd1D/7P5v1gu9bZaY"
    b"7bvLrIw25/usx2RmbcRt+P5emGny0v/tqA286NSUZi7s6ieP+OiAmztRYYdJwx8BI6FMkJVLIVuML4DLcNYZ6LM1k6kAl2vq+T2z3rmkoTasqYjE"
    b"AmoOePieJ0wLKV/bASM3Cr1m5su5t2W+/UHKY6H6hTcHiPrl1xC0zAWwAMeGTSY/onj9NNPO3x8MuN1OHE17SNUTYZ8Y/EXk2Tsak0AABjup4pqb"
    b"wprA70cf7yL3e2e62oPy/LhW8WtNkPBzfKObA7bma3m80ndIt5Xf/xe/u5wwuDu6LgUMX82XnYy7uRGIrZtTf8pvaW0R7ByLdZGXKefg99HPGEs3"
    b"Ib0QVHKe/M47XfvNX2wlPWzb3HTMbJ9E3T5qPhbK5SuH60VwKDZFMC5xPybS+qZ5accSYutcJ+7ZeNRZrEesDCx6ujUb1YuhouOT9Dawjw6Uihf7"
    b"VLTtqItz+5d+m4mCD6IYgN43ZX1PCochWWvGAfPPUQkMiFeD/NJkV9ONPfaCex0rXEpf45LIexgGwlkyu/noeA2pUPtTHpR4SpnhUTIFDP662GoL"
    b"cu8HMpQl3GajZ1hz5NHmfRSAqlR8j0mV0aU7rBgnSuOfGPP9Y1+Flv1ewmIdb4C+5dXXcwW80a8aga6LtNnzbBvs5hJHLQFtPAajv0TyzMHfACX/"
    b"AOUtyeB0l2Q8V50LUu589Wl4b/HI3VL2RtBucoDruzmi408qwaBycZ6RWgsVjinVdNtrQfWZtGxTkyufuaLZ5pRNCL/ASUTx3Np+e4JIGDAMucbv"
    b"vM7cTgFiwmVYdO0DRNNb21LrehWQTeKDkMdM8P9yyOX5n6hi7ItI0JQXAUAZwsg/J2fztnmelvS37BlYH30Myo4J2euePUgogoKI24N8FSsMFGNp"
    b"eWYyV4SC2t0HJ8HSMvAp3dSx2HHFTHgxGweKSWVW4U9xEbPP6z7fDlfBeV8uMB89Ift+A/LT0E+Nfa8PBxREqR+E5o3efTz+vEGULmfzvg8by6Cg"
    b"oqoIuGrBqdfii9knX5LUc+Dm0wB3rH22yQiGiv8dPf+JaMc/k+G2A0qeFPhajESu6Y8n91+Ezb+JZU3OG+Q9+axTJrAg7ZZu9F7ZGqcBz3lp8uRi"
    b"fEVYmo9moatQLvmuQOGbP4d5vucemufgZ/LXpW4/ZKHmPNDKqIEIX7xWGIUOiu3tJDSiNDv2Up79w5x71+d9mkU36q7jx6Yi518DPNivbsQ9LUp4"
    b"Xum9qfUDz87JMu/1ywp8KkIsR/++bual609ZaHfxkjQpP1vGv9VvwJURVazi81AiEJ4wlh8DdOOZbOdV2gw0w5gjw5LlY+9p4iuZRuABQvXiEKFj"
    b"BE0xEBFjMfyWAmuCCCkBzmNZ4+X96cv7q1yzFPZila26wqVNhn2VPutICMMbLap+0L0rGltrh1oL2udZZREcF+tk0Y5+lUJOAtQhgi/ETz0MXH3D"
    b"RmufYufCm7HJnll0vDkGSE7G/Egc3/fmFCYYVW3hEwfY1XfNNR+/rSIp+DBmEJWlOQ6PhDp/LX2EFM1jEGjunMJJw9ccFXC04ccfDfWVH6W8qPsx"
    b"fPWM/eEcNY+wccpjwRipkDR04Qmk7kqZ01tofClhcnPU/7dg6QhHxc/0YiGVNGccu6ATqLSt0KmdAywv5RdK0antjQY+pJMxAk3em7CY+pwTYcm6"
    b"S84beMGIUXYVuGJbCLj54YKH9hRYqIDPkXvgSMHLeX5aKqPpAsvfzPcwn23SpdtbiPQUIx/ykEdMvNISzrXRGQ3BF7h+xcNXygZ2ZDSzUCykdPI/"
    b"r7h6Q6RT/jMExAMd9dP+8fVeOxIy3Zrm+VzF1j7qFr2Fd/9WS4P3JN6d4SHxPqE19z7U98/xZEkZFJkVWayI9a73oYrg+6jGoiE5/Fj5tIjg6ZVR"
    b"aUKaPh/9Q4IxfK6NkVIjlD8Dm+Guq0qzKFPw/snLvS3VL4DWp3cYIGr8ijho05uJI3RV7fhVewcDq+WiQ4NDw6eus+2e108ngS2ae9LBmF5tumkI"
    b"kkVPxEDG+JBM13raoAJ+GQQ0Mv3pBVHLp/jW4/7QxwHRF+ovAuEY64Jn7sCDfBHdb8eD+EoTxmAalkV8cGyBuH55Q4HjPmL//ilSAcgHg6ZdTuku"
    b"7gtFID8VZoXw3HQxBIZ1RxMsjTFfDOrDPCPOrVEhxUBDK7xRuHyqnTu62qptAPA5GgLRcvw5+sKZyJVe7Wp7DhV6WFQ70jxkDLl24Db4J2tyNwtc"
    b"S9VTkPnKJEzEiS6nd3NM2vfSSZFYRUfzHA0b6D9DkUbGq94eQ1RhssD1FDZtvA7C0i/u/RIadSNsYiGYmi8D0BXpBznsi3r956iLaJCImZ7Y+puU"
    b"pPW1a6fVdUkkdpi+KAF9UU/5lhMxSHrSEbyf26TPD/QXzbAvA9haxqendAecHgiq+sBLKE7b8lOMUba9cN9bGuG1Iy/kQpKhB3bLHxw26vUhfW3L"
    b"Rg3N4UVuHPzjpIX7zrxTwHmjLEGCFG2YLGGxDMUqO+tDtaKLuYOTHeIBPOWSLZiTIHhK8x2BvTgGkEkngdpzznYXugJdz/Bu0blIVTWJWSksvusI"
    b"rrcQ/uw32qNJy0xKBA1Nwa9X60T0hswP3c7j3oBS1oBk7wjScBAhLB4/noMfN+pnzntcVsm1LaD5p/hetB2Fh41+EZe4629oQ3U/Jgxc6nd/x9tk"
    b"t7DqC4Dwm+JNiRNMV4rKS5rzC6QpbAvaqx60gdiPa4YVdeMFLb7BCNUAjaZnbgPSnBC5vJ0Soc3XwGHcHn+wLD9xMGmXg28KwokcZtywPizUUuW/"
    b"XjcUL+RofoA2Q96nnfkOhuOY+jGQ4KP4whXUugnKJZWz3GshKIEh4zMpiXuOcZhX5mA9l2FjPy9hr6b/24Gu/QbxPdv48sV+g2OjyaY8Op8OX4/N"
    b"qaFWRkyooCiLMklcrz7SZMwys+FHGlOd/iA+WkycajlXmzI9O6DnzVpADSteml++XlkF1WbA+luXznruj8FlTrPmhDzkAYEcoxl22ZTLNH6a7q8P"
    b"qkoOn9+FMpwXSSp3Qzf7ibgTe8nSlU6JJYHdrOGqhZ/oze+KGm2p190CFmeI5b1riQEXjgtBdcfK+klTjPFNz2HZcuFfU36dit/2614tmvfjZo74"
    b"pb8hxzLtFwIXxym81XTUXOaf2N4enoWF0vP0PqezO3dQg01B39OL3WgXfhdQPNv84PhK/drhD4rmr0PBUJ22GJdZn43vKhDWCslsy6uvufV08Uox"
    b"eO9OLDs3caAWSFZAcO+melXMsSoAiT3VPUPM+RgR8RmoAQ8TXi92n5/nGqgA/fuza+34wwRFSins6tdUgGg5AlJW/dVwHcYospHTa21IaJ9dVYQI"
    b"H8geeP3nphWW9MCoJCW4ShlXjdviQLYDmClHTMNc+UbCH3h1i8fIt6UoHyZOjyjXfCxegZa/izKcT4cRxy3/qgLOxfXXY1CKrhVGSGEM6NW5/4ou"
    b"HIFPnC3RO0nQMEmiCeJYi4wGan1+XWtDhGDvmgZDhx/sowGgL7ROZX80312gqVXzR7E0SRc6nWYvpig77GOCe+E7bWdRc+E1UzqGIhqGtjroZgae"
    b"zs9NoFk/3StYvpORJiF/jIKGPs65/BwoFYJl/fNyxS0CGPDDCOUVl7s8jn3lelJHduFnGiZZUK8bVO/Ltt2XfKXhnc7bOac7m3CFFg+Imz1ElNBU"
    b"7UvG+JutQsgit7XVRUaG2R6d2vXsIQVH58zJU8BqE+S2hQna5BifvaHRocnoEAx6/W8ADqSMIMDCdIOzSvYGbJrFh7JGuY9GMOA32T5kHORaD/uI"
    b"/nAe/GGr7mYKUsz9JQT6Xn8ZGobnXlWmQ/JbfAXZr/ilHd2xUDAXtTsJtPhuz4elvnPGQuc6j9uq9DpPEeo9Fr1KEqoj0AWPHziurP0064bhjnLO"
    b"Hp49CwUUTP09ej+Dbk4bJFliVUa4KYW1C0x9aYuvJfSSSE2yljqMsCJYDgEDtTEN9ako62jDsPh9oZc8FxDyM94WZixza5z7ncwSkRlrL5fbLcuZ"
    b"SsG4nOy55pHlBn2Cbpe2Sac1io36VWO1NhIdQiVO0RzkafBaQNZsrL5EkjpbbiUczAu4JnfAHeQBXCOR/zQbFhf2AqZZdGbLTRxD4gcl0R6AKNZ2"
    b"dvmcQQXxNZRQlaNeykknR/9eCzGTJEpqCs34zm4E4qUoZeBkRqW7ORtuDEmPf4uliEHXVXi5l6TOUPeHrLxHZlS7xbKnoPttOMC7gPfT3TASq6iL"
    b"RorfRWuAuPl5lj8Eh2gZhNEoP1IJuO5p5d/tVpe+X1Kt3IUX5xrPSHmNGe5oV2lAYeSp1mIIP9bhbOsdtndmiqAGB8ALkhRFf2F0AYZ65MzKWV65"
    b"eTCLPG8L+kVv6OGhD/x1w3IjCuiXy98Rtl0QxitsxT3wYwD5A4y0xwC30fWKrXMgj1A2ply4OKF62+GajekTIvwIpjHk2m1zDLe9ae4o1jaYNuHO"
    b"ehDJR39xubw4Yf6gjaoYXGtYWZ64SMuJDAKZ+UjgH4AITvVVU1irFQcTMCGjJ02zWLMtOF8rt9EGOHrPf3kL7vgs228SVAWJdhDJAkzZUzMdAqBP"
    b"PU8pDutLTQyQju1bFwqqUT2RGV9FxcJFjTwVcp9Twlg4Qd8pBh4d3mfZZ1eygnZwQ6EaiDRLBu9Ikw5x7X2V7GDvQFD4SzfydNZYmVsLTg4K7x/1"
    b"IJA9Ziqi1+UHXXD82gfkL7YuDd3P2xR2QDdLl1GcPv+hotRDCiqX2Bct2lN+gCWM5sH7CAxGn4olS33A1YLya7bKmg2T4UgCZFwHpepNEE+h6CWm"
    b"4fgqhj5TQXYVxrzyj0QX1PbpxMFEgLUKa7Ul3P3gw2W+ZhQrdc7TIUeiTvPNn6ZHAFJ3gUcf1trIAempCgak7h8VATjThu0Pn87XLza7bzI2TaRj"
    b"vG2Qa79WzceMiwD/TnpzuLzTklh+TzsJlDByqdAF62QUKf4H3i5pZzBDHVDRwcL0MIleq6ypuogsE30pvoRtNC04uJfx2wgJ23NreK7tTsqkT8bF"
    b"1EwTccroZz6umk4OJHaeL9dj/bXCmCftXnsVHkE1Dk8FVUqfuIam6jqUVtD9g/Tmt4RuN4c7m69T4hcl5Jv0UJSO0Ls2eDbPULiaWU9U4kEyZDnL"
    b"OOGEl6/Smvrs+1TqrD8h16yUjEUKDRnlSV4AbkivtzfOWkSC36fXk4W3tIKM/xVxa/D018mEa59oVttKv+O4VIbAgi7V8uoSQROCj37LqYfvkcL1"
    b"kQN+e1KMX/1pWbuZ9mHmcPx8CH9S2JcOR9CYRQieF00DEVKQKZCwWf+ncBN+DnbWXJ1rQzl/jamawIHOt1HX4eROIA9LhqqKTqqfWKgM4kKvJyPV"
    b"QQsJkvqusdObBYx+QLn0KgTYeJOAPgQ59nYFEcqyManedb0Mt79U+Hx/5+7h8toU3ccG03zImwwEdD8Msc8QbgCXDJTxabDiBIDqyi9jAUEEAC/C"
    b"WeigOnWGF9lEFqpXPmd0vltTFk/Ar8gVudmKQU85IlLEYT8OjelkVKt4W+L7BkHlaoHElzZLGgEIbLVJivxbmwvIqeJDWe8MU7qqAa6SGLovXZ7A"
    b"eQbqswCNxFn7JwpkKvWAQq/qhsCzLmdxbj0IZoXuh3077HfkcWj8IS/nU1MrEZ9jRbc/FD2XXua0j2YKnfJ97KHil9UnXfCVj1IjH6g5E+0tDA9a"
    b"YAkIfkANV1cri77NRjmVve0sxIJV9fvQXEMpgeZtoQMHA9mpIfBshfNhEiU0TXQDqnkktepLuqI8TWf4JTJ5x50nAKEDht+egM+ihH71yzUCeAGC"
    b"xfdABl2E/JLgaiOe9mFK0BNkcKNP1xjB8ahleJa+u0/bdbcO3KeZjQvtg6LcisZy5aNEPZ1BL2M25K8q6PunhqmIraM+UiUKlHD8eXTlo6a/8EC1"
    b"PNL6XvyQEHRgU7/X/ZKYIrICbKmDLZb/dCYrz8PMuhtwmWj4Uq1DlMvP1sTKmAjpHWKoS+ng111j66Uzy5w209DGXOJ2rnebTtUrHR5JTEe1WElW"
    b"KfPG55AhSdg+DbcdTvmqNr0t2mdH/at0dvwzfmuNqHMnBQET5WyeOtI2itqyVh5C2USytAC4x52foWzKKP7U1pddDgt3gq2/NYTmP3DVuRJfeeZI"
    b"iCwZv6ABf3hEAOzPDcTDoNEliB58ZPefVoX0pqChPKiCwnk7rnKJhn/lqa/jwFqUSqXm8axs/9ZVtSrOhwzr7X49WRvBrOLueZb9nqlNZnYm8g3Y"
    b"qmFSrcTyVFr5LuT2VvTxcozEQ/Xvrknf14Nkom/dcB/bXo+ylKZbTbtsgoXAmwQVfq/FTiWm8JkaAjHPlVEuc/kQCAeCGqOH6fDOgAdmC6+I9+0X"
    b"yUCGmlDBB97wHED7tcCouBUcY6R8+7IWm4j6/WvBsjjxHPkS12+8flTiUxX/mb58VArffgOIRSvY+tIhVtEsa9eCn69N3qXrPY4aoukVUHj+1kLR"
    b"4dcyXo5vl9Radm/pZDnx96GMZVvMjB48H2EdPJTYM3uzd4aeqNcYRbuJe0hEKe86hMR47sr0MGmbuWG54dUCRfi6IyC5dn89QZPAxaTiR4eVHb9K"
    b"s8wEbNh+1jP29ZUXQTL+LE06w4VioHemaFM5JqyI9/KuflxK0XNEVr/Os0CkruCsINZB449c+Znc4hWCJqPV5ycX/tK3ZeWTQxhrh9AybF+zpOXv"
    b"EVZVIzKgJ2x0TdvrTiGrGpcFm+vSdkW5ymVuzeOKyeatvPqdIpWU0Kyig5yY0Rcpzp3qnU9VbfV6SOsqxoPSS175ui8cKlsAWQN+yciUDBD+F1Py"
    b"b37LhedfFl7Rzw+Q9bZEhb71PyTpz9j6M7r24tgKkVJ2jv1Q/Ujaagi4bLGFgJRz19vLh3zQYMrtTwQxHDFSmSBo8pWP7CeH7saf0unoHW1S/Ehr"
    b"dangCW+P1EPDYBcHufvjvIrG4GH2KXbXgyDchuhzAPwpw788Xs0yN/X2J7Mp7u2E4KDlxAubNxGj6JPabdTUK0kUxRwBHphVTjHKJlMw81rdmPvN"
    b"UHzCBNLl22O3VBtocQgFvAmE8VyHCp9ElCekuu+QucPHTXA9Y5k2D/SJwRqYR7yGHMXduQ26UUCJNRcTBmluGKkbqkdIxeE5TSRjKWwF43PFjjA6"
    b"uWSY9HT/4JiURIgoQGNPIrWuuL1tptKg841OoLXbLxlqns9eD0hLrsV6BybP0tUyEnDHkdfaZmNjqUfdZh8VmTPUQZz0mqOs6acFgsXtnjrJode/"
    b"pZk6bzEd4FXMeArEYxh6tO6/DOFChxLPrl/2ms/u/uROmiSfrCzOHJMN8d/Ff0YmblprDL8uINyw8KxrlKII20dqFPjLRs4ZfA3hW0BDYHPECotN"
    b"lceAJlazwe1YxVIKX61v4O8OmQpM/pRCWejzXKcz2CMmMdPvOGC/3f9CzxvMa/gw8JxH/frsMRr+IhfCkvq4gqvFyMaqRCN4U1tgKdgnro+qjJYh"
    b"npj9oYiyE6edeIfAvoC7B2FZE301RQKEXZ543ghbLLS8MDYjTPj2Ys7y+1m9S32wYXFijW0YDf99rFADWfVlYVrZeu5VfNEjZbGghDTerJSWKLht"
    b"FdHfpkJb9JfkGsXCx6PHCAyYHvzPEqnh3dzo1zzTqK4U6KfXqU3DUyr4m5uHORkl1OKYjyQQ4Keq2wsGSNVLYoaQHhJSwhPYGBFoqvDHfM9inosv"
    b"KZvFU4hG7JaZWR01EJJp19hvEXG84YbHr1DRS6J2uIPsZZNG17dthLdKZiRl12M5a30K6s7l4fevRJFda8ebQlPzWoDtc8HZjpqlZpQfERsCBCuM"
    b"OSnAZHkhEjgnpPt9J0K5w3bzZ3D93sehKWiV6sPk6vQJBPgFazh4L6Hj2lrcx+uVv3VELuv4+37s7enfXNnImdqV65iXitpnkwJKnyXSrj6xfM4p"
    b"s1ZUVtN1o4npN4selUOG2fSsPLSzcTeSipNePZOJn+6gTDVH7FlBK9wUVe/p6Sb+uuX8uwSvQbrjK8Dnyv3gt3IUBbl9JEcEQkV7E4HlwvTmZdtI"
    b"ETZ4eKrex87M60uhgLsDFhAxU/5+Vo1gv4KmxlCNH0wgBMaVVaZ9gfxLLOby1giPx6hm3nwtD87VKpUul4ZTSMMMmdT66zMIf+GVeJCsGb3JZlHp"
    b"Ip6vqSRJOxEKs4ZPylDKx4ImCD0oX7uUwNTQtxZi6DArTllL8+jLnHHRakkspBYHsTQg9HW1Q8TpIBHc1LfQYxf38SO6/RxWXOxGeBX8vQY7Js+Q"
    b"2xBD8lTux+M4MFd4O6e/F2mmsBjAxqSzlEanue2vuwpD+4W3zNGCT6L4MGBwjvEgzARmrEZnCrQxami8/hy7oYWODwKXWrX7Pfdej+BAeIlC1QQZ"
    b"tJNdxvZF1gFSRs9QvVrQYvaywPfhNdb3fDPWs+2MDJsXv/d/bkaYCIeaEh9H8c9Lu9OGlxzT1LPMT5se7RtPeutoK6IqR9Y0FUtIFHwPY3xxSkVW"
    b"eXjqrR56d4q3TD7qJDjkHHfH3HDWzkkTi1GIQoupFBwdyP19rWE5jJ/A2v6VLkqdoq4U5S+89sbH7Q7hov0FtaCQcVumEsxnWm7NVIjVwoVbfBQt"
    b"tWuUXxXC1p/Bw/pZ/7RinRea/6NyMkbgw+4FEXhjLSjZ4T4w0i2R+9WySlQXRNIjo8pYz5Lwbli8JhVqPf7Kn0ypgcRO0/ge/fwzEyPO3kCy8lkn"
    b"geJSR2TmSR5kvKO/BCHgN4oc1FLH6+VGukgEvfPb5r6iNgf8BdNLqjqQuRRB9JlsduuSUaBcfEQTYLBZsOVQbAtx49aET/Ia7QjM4nwbSt5YqBD2"
    b"+0hWuB4Snk2Zkz5VESRW8Sr2WDbyzk8aQgLLn2Ji3wl3Kx23UdEE9b3DGJacFfIaITHbbXG1fBx3akHJImC5UfWoU9OuAvvg84Le83z5LWoh/cJH"
    b"m3nKkw2QEK1DZx8czVECLLePudcaF/dSqukgZezs12inoFzG35F1pRTTGyxr190QX1SKPhXEme4myEROwi3Za8oT5jKCvzQ3Neo3K4qbV+LP3z04"
    b"tcYDhKSBAerUOl9DHD/ZBcL1SFQQ6sfqgWi7IgfjJttF4HsW8o4NVq7M8aHbjs1AKtHpi9EQXBZAmZXqwyplcsPqJeJBYoyFnC6uvt5qCWZF/ITy"
    b"G9gz+7t9C3L5JB2oGyuSYgXJpL8kCIK/AecZjdob9y20z8+kYLF+FDmSr+CxN1VW8BFMRELdsfDrEwQzc2v42ospiHipJWTw604fVT92u/0CApbu"
    b"RYkjKPHUqhN+Zl4Yzrz4fEeZrfycF9sh2LXII6mvlZdFeHFRL31jOs4qV554F+a2NNWdL8SqohHu3URQ69L71jbHTfqUZLeXE3baOtvK9LFFI3PH"
    b"LP5pjsvG4t8eXSl5Cgd7mUdL7SYBB8oWEchnQVZ4CMnFXQuOvOHSnyCSdTJv9PUOsPDvwnMQOy9J0tWmKWO4YKPjq+YPK380B8B7J5XiWh1Tn0kp"
    b"7LwfKtOk8WM2O5JL1zjPQj3sBVc4s8lhN/7RPiVrxsEp6hH86QZyourt8yPTPkabzeQ/RrNBrIidupvpkapr2qidn1hyfSr7CT+qWCo36lkZamWZ"
    b"0veCBfT3AIQNkahqh0uX1YIwrzoB+8nJypkJv8E9NL+YMfTsKgmJJYQ6O1EJPK3EoM7i5w4hBQVZpR7HceI95v49Lsx+Sj+s6MkAaR/Rwuid1H5C"
    b"9ofdsqU46P5It86tUsp3d6pxeA0xtCTMe+iiq/cb1ARNo9zSHOzA4vsUzYiyivO1KSxRU2vJLLnS55eqPQJhovgDzoAOOfO12ePtBjx+0wjOhI6o"
    b"41HKjvn2qoCflr7UpFKz6F1o+FARIl+H+axwyrjOV4HEsApS1uU+RjBMAZMGmb/PaC83xJDWJ+mP5WKJXHr7y10HvRHcCSBdBK6KnvGTpwl9J+rZ"
    b"+tSrmYZcMmdlcaQYz4mlqPPtLoFGzmxdOjdriWRxrwPn1VaaUZrKnjln39eExtCXDUFFBbDzb1Vov+WYuUpmWmq4bgJ6I9oBxbMsna0wmYUOd20o"
    b"o0nq3XWy1fnuxU5tXLI74lmucqC4T9rM3yCm69T94E8pr8IiFgobLcYKT5mNEvbrrwjrZLjx7+wsuF8qQD8BryIjMG/SWv70Vod3yzRFUHi1/MxY"
    b"MvEDFtjjiqedHghztMVP/6GBhZhhy3MwgvWSLr6YJHZ3lRzhVB2t1pB2gLk8bDlVsWBeq6nWiGA/1Cp0avzwK8M45MmfPl/ffPddKdzOQ8DYqdqf"
    b"VCVmlEOCHGa9IV95pRa4WnXuK+wSBtnHeN1BPoEftUC4pd9tFlFtniONsYsb6BHWQI5XpdXFzpZF4VhG2Hwhb9nLFk1qnR4y6IdnHX+AZ+/3ATI1"
    b"d4Zz6u/atqg6y9tcu4+myL2oH8Skeb92c0k5zi6EhJkUBCovZmVjoAMjnpE3gvplMvnqHkqa1kGpSP2RfiKPXfSdF/MviDCe8qlRdPMviGg3ytFx"
    b"KyPaQopWPKF5QQdHT+VgN/+YjKgPi9OiheAUuBpW1I22ijeuX25+0BU0MgWGI5oFtCFJFPQqtLbNP51snQuPyAQD3UjrAd6O6KYXf85ozAj4g0mM"
    b"iDc5QpSsbW66tAvq3rrH63ia6pP8esX9BqIbhygsd4wG1Gj1IAtNcMJKXXsyrwm7aYUoYjtlhUrjn6nMyuezPoy7qULTY3CrtVCJCbo6HHZScMti"
    b"d5KfwVBsjmrB/t2qop3YxVW2lQNhQEMO7hMvAjNsfAr6lVMZQ2nSRlZkDV9UtlyP5lUOL19QdvjhKn/rLKKuGNxOIzius/jD3anVBSiy2oAWyIC6"
    b"SlCqq9Qkm8hVYduoJREP+Cn0loaCE/hv3fd39tmQ63laVaf50A9iUYlsInleODW2R9MEUi0pa8nQGNuEay2uhlRo5xuMz8NGqAOfUir9Yv2jaJLy"
    b"uw7q9nyrcOnfHXs/OTjV6ZjSNR9HVcQihMtojKV3tKUYmQDkkcFsg7Tk73HrYPG9AMp0P4TaBYhVN1yJncBjjRo9n0qDCe8v/mGd31DwqnbHwrwV"
    b"dSuxqJqr8r7zX2JEDnsHn+ATvrHVnjP9XTw+URLq8icQsVWm0uOlkBm88KGgwARUCrJaE7VxC1d8aRvvr+jvOCAjyn0FjojPj1W2L/4IhvHOXPvO"
    b"PBsW+idNvhHnfmF156GkDHDC6JV88bnYPILoKqkf9ernqq1mlPZA8TPiJSKvWnKwX2OIHrf6QvNj6CcbtoaFeF1ASwczqDyvd+PJbpGNQog7nxy2"
    b"woOtd1l46CHhrl/0Dpn9CA2GOWCWTh2A32FuwRZmUgplOF1B9BeYHSviGMByk6/wUkucbU6KpVHH8h6H/JSf3F1CD3i+8Zl6PjuWwLqAR2SItWMg"
    b"AwxDk3bsbpd+d97Hnlp4ZMIqJ6n8buArjCGpHGE7UvSXve4oDogkOMkgZx3qHp7wS/wOiA2oe9rNtYnF8Mu6J/PaGU70pt1VK/37E/LGAAOc9IAr"
    b"e0u3w9S15ynnIlvUrzE5OzaNRuf9llkuU15SZiSoK5xi8UJLHFPBvGJ1H3zzGdyymAXI/h2v39SnMCLz0f4ALPKhZNBOC7nkp8vXTQkuAEHujdNj"
    b"T7hFSkk1fHs9WdUCapWKlTTUmJsmsvu6uzDOrx93Ddclw5RVp2yto4QyVmGm7ZeZZddDluPXHOhSTm7QmOrYprYoRdXFmOKIs+u23FVHYSW8jAiF"
    b"nawO61W7RLmldt8kCSxf/3Zzj/Kwfas27Ul8eqiKd048Eg141bngK0KGbUGfSyd0Ifygdghb9MDdiQW3jSlePrQpvk31Nte9tiqUubJTCgp//TtK"
    b"r9bZ9ywKwY/t0EHlbK1uA0LHGTIxN1bCn8kk9GdROR3SBCb+E2v/sp7GE5A5+jgkJsnVZCJ+0Bgxu9B6+8ntqLQWDdgKruoy5sqpLnr586qHF+ic"
    b"hasMCfmKCG+53K64kBUtY8YexBh54vnrYdRGgLLlWCKDT+8QfPnbvwO9+n5n6nhxLsUUVwNz0pobP1nIT4qFqzsin15xI4Is03UQjuOODShqZzws"
    b"aJGAbLAOljmR69zjvVYEH18Jazt3OiD4EIrV/DSkS7vsuDwlT8mFBZaeYuavSgmc+9CbEYfqrvjA4Tp5RHC6Dp6vC2VS5w419HwxNHlTCs1hE2MZ"
    b"RPeyBO4KeasjNaN2NcUHTO9zrQs/nwVMIHI6FXwpCth2+gxd6DyIW4CPvuh2YQ3L6VlQ9Iqu50IKlx38kqqRJ5aOhyzvBr8Pib14w9mhws1mbqY1"
    b"gucqJUlu7SwzOLaU/bXh3CR1dxAkggZuvsBMu/u7CYu26JG32K1CAZTRk7yol4vTHQYHJNbDGJsrN6BZgpXyILo+UcEoHrKZHIiz9gOtS2W3Lj+U"
    b"ZwWF24mv4AswjiujZIINpAQnCBLpC0LIhO5M3eixTGlXSybG4Bvv3DB3AVor2ofuYyr36OMLRxA3JczzYVZG6FkPK+4BIZ4u1dbd2uqRQON/Up7x"
    b"9lqxCEb7HF8Zj5Suy74buwbjl8ajQVdAR1I8gDyPh7CyGtBqO1bt4qseKI+hiEXoHKVFPWaLK8tTnlZgmh0TQnd96sTZefJbMx+el3BfkofMXj+W"
    b"7PyS6LQuYwBTGzr1e2cJk1A5w/NL/5cPygfpELKiwA+xgLB2d/fHShmg+j14qWD7VHCm5o0ldUZgYvKx3glaR4QvBTIH2lMKoT8YZP0wsMYZ4fvS"
    b"5RSS5rRkT3aVgKXZRiu8RrLnJr0GOiwOQd+hzprSLd5IqOeRQaWrzikH6Pnv/rEo0/Q3L10Hje/Ll9M0KfrWE6jQTG0b1jqAYfqs6gNKMwg+EbiF"
    b"Sir8RK2oG3CowZ0uO6hx1IXYG1f1JXfUOQTpeJX3bERKN2kULHYmf2sI+GOf3B4krzbuio8YL2v5eg2Hy/r9i9aP/nIc/2s+UBWv7REob9Vb2a8F"
    b"CAGpH8qJzZidC4I6e43+qa6EAemTF4IxhtK+q3hoWbkExF8F4dnQ8ktefvDiqfijfK50pz3TZhENM8i0CNnZXZDSF5bOo1K485x780Tu/cp+8KcH"
    b"Ozmbe/LCOWsGPV7SIBv85mRWIGY9IveiMhYib6VsfsN2yuFSzGlS0PEPO5jFUbJSbUOuzB6OptTIggV5so7jN3cEE1q5etNIp9g1VlMxzMbg5q4+"
    b"pV3b8APXNEr3AI+GzMYzbfM7DCfpJZrDEHqBCpJ5vOsAzpfitdibBPKNXBMjUeshFPmjxY7/jpClc19gruBEYuaNm8gLywxzXNNq+3IjjYj7CQtp"
    b"FgGUbWNP9v7AWPWF1SM7corcRziDU8aSTikbYMbq1SyUU1wzgEAVdP3e2ddWnQJ+fvo6rrAcOd5zsjuXmMP1+d2cVHhffuSywUQQydVNjTg7TZej"
    b"6i24KQJON34Baj+r6Zffyr+zedH0meGGMr/it/9J39/k9EHOs6+fFJTkF5zOQ5XWezy8NEM+EbV8R+ASDnyyGIJJQew/ms+hvWjN8iwsNB7aUMol"
    b"8MwU++ngGKXqKhbe9egvupMsoeg+t0alfhJHmvQoU3VptJpw/fZdGziYjpxJ7NNWutz52LK+d+lyLaN0AZssZj50DvkhFenLpdN0mCvLxOz4Q+PW"
    b"INIavlf3iEbdD4gvDhP+49Bf0liO8iIiXSzDEvrcT6b7pfkAeoQaAopiYVrNi2etBvxCqGxm2k+PloMbBCj0kqrvcxapf+HTBA/jJeJk1msL0TXJ"
    b"rcsNQ5F7v4WsRHEor7SWiBxI6cXyJEyLfwG8OvGIYiPVfTNdkzOYQj5ZqZkCTX62o7VNjiPZrvuq02/kZBRKfqqgAOwte2PEGptdXAu/SMKJkmug"
    b"4rvJO1OkTvUc0MDKnx+aYRQdrjvlM8qia32Bofw5FUjjFHFbgiqcmpwK8iA9GFASQcKLFZ6N+IoZNcPbHx6nwY/FQ9BZgEDhogJbCzTwAX3KrPRX"
    b"BxMppWUZ5Iodshhu/jCV+flbEGmtwY76sf2P4gF163eHCuyo8+b77JEry7ciMLxAH2d9Sgl+MLzomE4THW3Tb8m3pkJoqzcIcfwwWg4md0yZxvxb"
    b"PNLjEWF+pYaDktS98MOSFfEo57QL283iz47N/hakR7rNuW63aYcDTmjHO80Q7ePkfnLj/VwyB4isvJJH0NqcRjS5P+7sNg4oJn/+cYflvkQU+u2t"
    b"8Bk5OuPZpJzN9lSX25PWkOyh8drTBAoFzyjrixSlLUe7oAkN9SCKdFDmeh6ZLrpaIxN/BDpkwVcv0j0ZxKGYCPrFR8/nnmP3kEGI5EouXCh+I7Nt"
    b"ecAQTdrHh16Q/EtHWPWrjo9gT+lWUosuvoXdXcVA+X3FBgeFmPwU36+Oj6aANzqyyqxCqwMlDC+1iZCWP5fqx/RCi5ao94nI0wFfPItb5kZ2MDe+"
    b"MeEbKnrZo1vBD3Pis0Q4eN9w3iTtpXaIPHX3unJ1vAr2mdya0uwHNPOjLPTNuKxo8rZaG2f/MbPUkm5UJmJhV17/g5M8N36zbY+iKWr7L/VOf8OZ"
    b"Z0f6BuuuLNxtJc9gfFFOjSKKqpTiMxJhwhT151EP5py6HFGPFk/hdD6i4Xfvc5kOgrV1ETfTyyyIqhqE97lgC7eMaLOj3ihmjjFupab9eiyeYzW6"
    b"xR1l6IOJjoiNerr7wF5ssbTVcUn7UaK1D54TiTh6lxZEB46Jm2fAU9Hlme3KyvroWlIj2DRZO/RI7Oi88KPC82F1WTIiiH0AjRHl+ZnpfrCD5NnX"
    b"KUdUYMwDeh3RNcR4DQ7BDFRRYSWNcxAWfuyqEdLk7EYl2oCbR1QWue7amiksh5ARuWOkv0yyNTaKttOHU5uThAq0x1O5tTVkENmsyXDWt6RWWtVG"
    b"mWEQOUTSDzHpKa0V6Ccp4kLQLF9jGG4TBE7etGGNNg5Q5nj/ESB6mMAFF920Dr3UlCNSYax38QeDX8bBVld6sCRFuNxhvDNdTuutGZkMuJpdod7f"
    b"ov/s41iK6H7oGgeJH7KyaOPMa43d7Fi0aj8sVCmnzZsVovybNAQjEnYdSW+s4cUQ1NienhrR/fh5fsU394QwfkzUr9sHUspMiVVGyO2h2Rb14ydz"
    b"60Oa8CuucMg/Kgp4MFXmHTzZw09ZlE/qRpw+SFvcm18/1Yi4aRHLZa36okiS0asLQzz8HEETrp49RQbyFc2JiI1UoyI50tFoUzpwCVGFaHsiGLje"
    b"0yrpZ6z3+FlvyZ2uIdoHqMhNesDKwKPgEkGJvQ7wFYz5gpLsfjCjlV7XKFxJs+A4aXw4z1lpINvTmcYo8NDzcoenB+Q0qq6WIyPbwSxPBA4WrqdF"
    b"WQ9C3m9sqPHnFpDRVX4I4DwrKN1hYC0G8XXC3TKdVlW4BVuvCeHsqlt4+lYjanFbutmKyWfMWiMIVHE/hN+KQE4oYsYvGe4Iv/HkG6OgFMTTW7oy"
    b"oPdFhNo0BPX5Y97s1DaCdCqE5RuC+OT4VGpaDnsVjd29hb1HJfUyk8+CjDPRubRznlDNwtGGou7xkmNZ/mYH3eCDRj/4S2avckbNNwEVlHTZ0h3q"
    b"AZ/uHGy+cZQTEk1aEW+BMQbjSwn2MVIwyAo1eY9z217N7VGX6lrFik9Ylacg5y+jC9PpqkNrQWyZA7cl3OChcUDnUq6OQ548wxVL+n2ssboNfxS7"
    b"+XXWVzbzdukQB7t3twD4lQVb+C62MSF9JzmRZeK3WcbJLSU+Tq0VElec2/B1e7bVX983hHzHEU7m8gfkCnrLTm5BX3yWyYUytQjSt1rgiMuouxg9"
    b"uEF/S785zPQshnt3O1wXmF1KThzftIUpctndFUTOToE+ZgsqLVXraBgCz0ii4cxgnWFnSJlpSb/ggUARdH3GJuXonp8C7SQ2EI0DM4fAq4Er9GoZ"
    b"0r7G4NkYoY8+douCyEmDbbPAxO7qP8ggM9VFCUe+OpZdmkKmVa7r9dRkY+SOpOBc6t/QnaMurfM8pZ9hKZy4cjEUPIBeKqfYkKxBSCq6w0MaJhr4"
    b"QYVGkg0FHXMySQB/xqvZmxSkqPHPasz4AB00QHjaNHttffD4dRA+fBlnNMdxw/QsK4k/RTIFX4my+7QwQH3pp85EW+WyBU7zCsbp4a68f+7vS2uL"
    b"G3BJ5PBhpwo8MdzCuixxNg8+uR7Vk6MjIRpQZAiaE3KaqS+/fArc+Y1ieJm8grxw9pgPB21r6qz6xB7gsw35Lov7gri9I5OCuje/7m5Uv8u/9S1t"
    b"U5gSk5rwr79xszhvKxnL72JW7axNtFvQk75Cqhrjx/HlPOlLggAxHaorcqWOf0eHYIMHWj8ezv1kDb3Z48ECdjr8ksuuorSvNstmBalZLiHhrjF5"
    b"Ws1mXsmworC+nvnavOeyi7O6LqAf3yFrrKuM22LEAIa4OjyXVIfrNIGSn7Y5H9zOFJMJwKiKXpkPzwugwlNM4WhRyF9wzXzq3Cr3wgjFI+eWGM+t"
    b"1lRlN0Ah3h93/0qSc8fkFakfYH0cKw1dSSza1ph/CEGYnHQ2r69GB4YhBAeGTpP9dstPGZ4nfspkQjV+ozgYtyGieOckhvCRiWPl3ZL1Z2FoH3AU"
    b"6XltDaoS+Dwa3/Ny5aONWkOoP0g2U27NYAQXt2L7W3/yHhUmxADDIBmrgD3CXh+fn9pVz60vTmGa+Ecx+Kcr4r/a19pNXu2z/DQwHL+1iSA/GGaW"
    b"TPu37EFXVJrbQFGFacunEB/JJFxxs2jFBiQktPJm7k8En4+f/OJry7m7R071eZB9ky0OH+htmmul+FZgY0388O/at0i1qZJANtqvZ9MgYrcLtQkN"
    b"X70fSsIEos/f6f0VJwNisvpdj683YLa5UHAsHoINYuGAWtGjzPPexaEvHB83/LhlK/bezk8T5Z6vVmL65zenCNyJ2RXh9JKzDZCMbwyH8/7inanq"
    b"v0g9VaqggrXqVE0MVkeF8F0D0ygdmx+VeWQapMekUvA6mTqBaZVRUO4XcvaqLgF3ajwIcBvvEoOr0WAt/LscQaumxFy/PjZP96/yCNsbkj4HpHkw"
    b"Vl0PD/lEiHIapUq+115ZNLh7TfpWEKW7/5zx0ArXWdh0VmCxmlPcEGK4/ZxBcNS6D+ps9CMYmDskAnQeKWvYdBXV9mDtMzu7K1QV0b0Y/1oCrAst"
    b"HmcFaZPNuoe62BB+2yQfA+O54VuaGCrZqYFgBPrCmRVE641xGMW/z80W7E20GIZhN0Z5vUpYM9nF/zSUCWCjps1tsLhTHL4GSgP58IssERPGKdS2"
    b"NIiQ8bIb5rEpzFb3t+Z+Ejq6hUKxbD9RyUEIA0x8vqHAIrLfpsR8bt8IzGGaCFNQy5di35alR/zsO0gJJnNPXAdNW3x7OPKzoF/RSI/qKjadT1zw"
    b"rCrHKYyaL5NQ2y5G5gGYwI6HEuPDxRTXZ+Ns6vB2DFVYvJErMcFjCOsiNXP5TzUgmY4z55vhdZDB9UTHNOj+RIjaKmimpOy4h1AogWet1sXOKWfM"
    b"qX7eldm1wmHSt94gtvD5JKl+62n+9hx/x50vlfmLlyBBoNy5AVNiYAnwhv8McB/q9gsMfAyG5xdcqAVEEUsmSZl66CXQrzfczP/+3//5P/+jer1i"
    b"uv+P/7ymqkL+83/+9zG2+VSU/7WmY13+yweg9/FfECSK/+vdhlH4nwZH/ut9Qv+2EZb9r/eJ+2ebI/5peObfzT87UQj7d0O9DfLXGwIR4j/bzN8b"
    b"EBhB/mlo+N/NX7fIu/ffDf42ovDPx4uiyP8//9f/XU3j/l9Vmpf/5//bGtr+/td/uux/KONerv/53//s3va7L/81/h1d/+89V9nWzf4vGIL+g4ag"
    b"f+8r2m3u0/tf25XO/72t+b+Otf8f//mSXPqvv9fBf6Ly39kLZwT2vwqIll5iZv9ixwgdxbD+P5sN9ff9V3yfmP+/hzTZrESqk6wotgU1oR1ovO3R"
    b"ZtCJblQntQWbvh24rNfmA6Oogo5cDsesgqR3JocpEMPzG88ICNPafCPZgsKEkl6Xmn1dsoSrIBtaUU1v7AQac9TX/pWnbC2lgtNqwje2mFQkIlCm"
    b"SO9wlsDcsL+zNQ06SWtMIBNRvVD4tJ0fnPMxijwP7YmiMixUfIRsj0Wvv4C0gTxR+f0tWfG3JN4ZicqHF2BZEvrWjG01T11S0sT917h6gALtBIrn"
    b"2F/LDkYJMJD2K9WXCpVQjeFKQspLQZKKMXS1iXQDl/ImY31qCbLaytsEn5NcDhnJD8hDZEJUv2bawvYr6OI0oRwz5ajwExsxYsLXH1DnBpZL96On"
    b"EIQy2xw2AKW+1wsyw87prgZ6hzq1CdfxpCtqoeC2ZJ5xiNCcxy0LS9jhRKYCwqOwqPNVXHubaEd2SASFQb0kv7Odc2r4Ol/pUnLvblHGH7vzNXy0"
    b"qgB2UoCYWRcbIbCizfi+KLNn9NNl1oiEDeW/ISuq7BNcUFbscdrvJATpmTmnAbLySpjBaxLG4GmeAP/7fDMkZHZQX4PU5SUAJJ2lZK0uVN9ZYMm8"
    b"j5Y9jpBPCgSKoyx8opkORIG/H0neFsicdIa708x1xSwFP/9ooBNNerYub+rAwU9AKufTd8SmwpVtzjjC6gBjftMj0aNEguWRkauox9QnitHuxbbI"
    b"KXB8FqT9g6BqH67DFbusQEKRPpRAZSNPlYK9T8mEFbJXPYNRWFspxSC+Fkz+Y68U891DapO3EbleCC8ri9lHxLIjR8E5NmBZn62QjQGbINayhCHq"
    b"aWmcz+POC3BN31mEX34GSXqosuRAo8VbNy5Zl8EKVJpxZZ2R+tdhr5h456e5gPys8n5yG3ninbkdmPoDUvQYdRy6slsoKdA3F0GsCNX+BsMVnoag"
    b"WoOqulC4dNjvAfqYPfK+RZcOUewd72On26KR3WLNj5O763370SY+hwpPSfqsljVWZ7kqbL2kzzQ0EGUaDRG5MRj9Kg61LFU6ontMcfHDzcsPinaC"
    b"c8UMxZCX6E8H11TsDyoVl2Vdv3PTQnAHT3Fz7m8l+NJTbMdeHKmZBW8mHLbzrm3RFlETF1HiF/EjpyanpGZq5BZTV9Zk21jsTJSmhPahqIEsZO2h"
    b"DGzTot7yt/yyIvuTUteMWveNbHNZzYgfhvMZkYWE5tKHk7AWDZS23FDYbvGk+QcQSOwCpgds1jFXaXx29/z/UnTe2hHCUBD9IApYMiVLzjl25JzT"
    b"wtcbVy58zArpvZk7XpDyc1AT75xzcp/bZzEaFdFCPNs66nDFj5aSv+UxBnrk6Ar+CjRLeHxcyU9V+sgC8ioKnK1RGykHJy7ZG4JHpG4tD5hQ3hrs"
    b"gWkIKuDJYTFoUEgxJoFh7IQ9YEb8wz+SetMBmpwoH2UZfK4/KjnXxQxmN7IHvC0PFgzK3w1PIfDGHhVYCvn8sKJnVLPEQpMya0kfL2EwRwyzkr0v"
    b"8l7mYz9r5P3Mh9w32NxRa546Db6oLHAJ1YNvln0aKiptFzYYMurKDXnDCXCknlhPUd0VeYZNIu1+GjSjF0GmK/UyjMtKfWgzl4pE/Dq283Vywo6N"
    b"P569MfYEWTLNfrf8zYxM2AlJiJCTw3I890GpA+PJ0zYmSDKlr6MMX0UVYsJuLs74ygfF2cn3w1Pe5Okkw+sSCk6Hz6W2z4Vt/hQ3T8P7m8QLgWo8"
    b"2zTIT3ulXxBn8NZ8hFILz1zPyyHob13BFTdh192ZT1dYLY1NS5Z/wYnl//8FWbsw8q43kX79kb2NyTeySkLb+nLbOhEvToiCrAlvprob052u6Rg+"
    b"uf3ba2lpYNkyZ4t6u+StVHniSwVsStkPqw58xq8NbTJFjeTGBH2739PPUTDJI1CFjozf3XNCwhSMmGLxyahualWXTsp5JHv9sG52AaE2wCps7WNQ"
    b"+iBzDdPMC+z49xCpJ60LQI+CpTRtZz3LOhhA6/VnILMQ2qgSBN2HUcFS+makmPrB7/z2QC8PHwrQaPhhPnDDghh46ee79OlRx1pFWHQP30NR+XB4"
    b"i/ujhhpdH3yMxOikPZ3nqpsgpzSzVbRhV7hxTR/cvv1Xt2I8V8I4qi0RFe57Oe4k1e7H3e5YVY7p42D74yXdf4FPMkTouHn3mOt5fUeKKndR1ew3"
    b"8BNNpNdtozyrXN1RS7H99DSYsfva0/srE4FnuoIvVM69NMJ12eBq313CqbVdK541QSR512j5oXSE5O3hMqwzDHTL3TxiAWuXLUg5wiUlrnwJw7y+"
    b"YtSwN8mdQ0q3nhJGNxO5uxnE32qC7vyfGdktbH+3JOJOTY2Bbq1zs29dGt9NBxT0TebWeXX6Q9PXW8nrwqwPyy2QsEByOZ5/UtyUykbM/ax0rlho"
    b"4t65OcfLxcJQWGhjAt1/HNGd/JBO7872V74W0QNSNZjzZ3EaF93+QnZG0iHaqC5ka9a6bAe4/7JqVZryQzwfXnLwggvn/uadKRbkPvKT3t4R10Sy"
    b"53tHYY8tQjn3FO1JGxyGK4S3egcrjaUV2uDKk6MPQFjb+kkgh2xENROhg+R4dd/pPeuu3GxPRgkPnTFW/V0iI1hDtVSxOpqKU/B2vuLwLwz09RRC"
    b"p98xR2riyfj/LWZ/AC66T/jZATSHV2YZwzbKzag0iBC7TjWqc5SQaS7lNab3UPdadLAZuyu8UKBe56oifdSUMKxhBaeAQ4+xT0mp2vSjScj6RYmF"
    b"8krtC/ciCdUUVJ0yA2oRyLi4d2LPikKEBbew75l12SLlzXTY5lmdUsRDj5ozXwTU9w0XVbCO7vlMyymGSBySMenbNSVu4jCRPfHY7Roj2P5WX94F"
    b"Dj53CejgoEbjmeBg6s3Wc+5DiwtJzCPehtHp6l2uCEpWz4rlpkKKx22zFO4CjRt6L1EZCELnQ4u75mf8xAYBSM/xiJjSiIAHhNn/MWmTisyQ/Ow7"
    b"TsKhVbK2yNXpdbwh6qM9kGOKv8bRl2G536o2oaU9F1K07scRPrpydG9/40jr2QXvRX6xtDu2ZSqMUH7hRtVoGsWzM7+cRZFZQmw8Kj8iM7g4aRuD"
    b"n/7OwKM86RxZ+ZdyqqNGoCbeJA5XFL57P4d3ChGr2TDlLhhEYzDzwOqrbRyJfljPcHCt57nvKvxaQ/zBOhifH+FQZpYID8s+XLBghpjgkO+JNcD+"
    b"GsMXWlYJ2SfFztPhrAsmOOfhgR5Q5cUs+GrmeOCU/AOW//1B1dDpEY1QzQ+vlJ8bATmyenXe+K57kVYTgO8jMWoCtPS9/T2N/GPA/SoV9QNTJc4X"
    b"QLO+l/jYNSkyLfDbEFwVAewAFBdQ++cD7HKzw+R3w5pKpJKCAJsTrt9aAvZ3DoBvwBBQb54krPonTjcTjH4NivkywjXVtPzKvyDINr15M/3o33je"
    b"Zs0Cn82i1flXvA4ebWxIBqyV8jrbS8T3I3reLOii99XUSeXkz6lJNaUJNdv+77Z7bXN+0FYNpLQ0xjWDPpEmEyntlZXxdaft/WN91L6VavDCdgW2"
    b"NAf+KyqNtZGszDxXoLX5KImRJLGwtmIQQes20UsRKhK6n0b0Pv9kw95xI/pV9A9Kb2j6oaf78rT4ZRXpOnEhVxiVLMsvYm3zg4glLbT3z5V4rdER"
    b"zJU4qFJvzxgHRvFX31dmCwYpWqhU/uthdBw0Gqp14gQ9qc84k6OUsU4UkyXHoyax30SqzX07uh2qauojuCYrWdNxtY5meYLnki2bVVHXhTDjc2vj"
    b"O5Xy8vJE0v3gZcEhq98O+gbkNAn+3E5EnD+H9RSmJPwfPXmvdyhfBa35jIV17v4Jvd7yDmnZSu3WPCOB1ECI7JxZ6qIfIWXb7utEv0LxSQmIPMsc"
    b"qqGJUij4W/jcsvGHXwbosi99TJ29cPoHhOfG6sRk0jRK2/toO+mJmM8UG9hhgtPcbpkEfJetygnvzWZ0jET3JTyShHpD75Pf+ns72NYxRLcmn0BC"
    b"8SO0ruhG2E3n9JVwjZav1XF9HRvStZzGkSzXi/Kz2fWnF6k6YuuSbE0VOx9Ffmb1QopkFvHn61yUAfskdKhbC4Kovcf/2y977cU8vklrczwrojmg"
    b"Tdk0c28vGNP5EG2RwAJC2wYTAXfjvOZ8dvrmCUFzeCooeqLkCKeLVbtJIaMCa+//dPXkkyyV6vXwZ/lyIipJn4mP7Pm666norNZOSZFtAq8oczDJ"
    b"fj5kqHcUM1up3qNiQMCp3vjL0k1lzXgy+P6JlgyO9KzdGo/ujmPpJbzs1JwKIhFRRvKQLYV+WYVSY78vlv869IfvnT9IF+7twQ6M3rYaLEwpfIzv"
    b"qfIEJnKKuk/jqMFl5IDomOAFxcXJpT3k4zgSK+REbnDHSyJml5qPKHu7Ao9s4GicX8aO8Y2frIqmt4rVvp8qmCp17jIiUTLmN/HfMLOVufT7cvoU"
    b"dBdGJF+vdP2ynG4XErIljmekpQgSObiO7JMKz2i9UoSqkFIvwHegyuaoOwOhVWhNGJJDLtMytXYyoczXqTewZdbYVSajXNxFM1bidHM65ci8QxO+"
    b"rfM8RgSCqKAK+rDhA8VKoaV+fDOe+kxky0xwYf9icQ9WckhXltD3187Inh04secS7a0hgYbS6IGM4JfF03OFIZWl/Q9AxOiONxXqKY4sWqIVBfxt"
    b"AGxf3IYNkmFlfy7BA5JPPd4DFoR/wVB9BSHBPJ9u656IxFEm0x49/7rchKziSCKCzOOJsEKS/b+7G9iq/ZZYaGkQn5M8+CoHkBYSDzYi23AcDy5N"
    b"LxWiHHb9Fc3wBVF/O/IxaaOiSjEX9IzN7kZqMDHGpPXHAFqlykERC6s3u0peFHx/HwCnjq6fL8Tos/bLWClGoKZND/eLMuDKN95M0sa15b+cILxR"
    b"4A6Q0jshILg38MWmZoaui4jpXH2XHwbY3qYE0ygngfh0K3+/aza5iE7xw9exPw7TKEAbAx+AJyp3vlveGGE1uOGgg0M4nstFMpCLQKxp0Jcc6tSq"
    b"LANqVFBHML6QYKq3gyA9I82oh3JgLt9q0gh4C4E4+EXaFPy2dyGx4SCaKowSDmLH5JZme5TjCgHyv/wapMDoJVdtD7LqpYbtUEVhoN1wBp14c17A"
    b"utjyRCIcM3tXYGleeHD9Zg3MgBQkfDAYfHHaTY6Gz+PKnpH4Y1XxnbbSAp0uJb7eyCF6UxUpf+ux3AMUopiD/t1hnfG4hMvqWDw9lbKsZCZC8B1J"
    b"8xUtuLv1/TPHNLh/htjAmdO8ws9RpUurTJN/wrM8yzCH4Yo9UJ4ok8NB38uA0o1TzlhYVGrvSqj9hke7xIDXq3XWb6/4qyNAKVfyXeGdmT//TyaK"
    b"ip5b0ML1b9bSIj0emtm2VrY2bCUW4+fXTprnc1P8JTn6nIz6Qj0OkC28LAHaN7svvUhfbpKQRaKare8OPZ3gthXS7jHmdjOJqoYbhmsXSYdyYQ9w"
    b"S7ftrxqF9uxhihQwlim5h8LaZ8OGKls2nLtcfp0/chP+HDFyGWBZW+Dg3rvGz090fhQnvqsZaY4qmJvpjeBxwirUL+KtAXeswRVg24K8CvIz3XTL"
    b"ebwOL6QXq+D8qEt8FbCCb0gyCGSCVSo+5G1o8AruzQr2oppY9QnDCbp8dJwObyCFCPaoTlXWm+HVF+1nUzEmgCaJyD5ch3goJl3L1qHC/vKgDSkj"
    b"tguWLO78mHf+R4fG8qXlN+19sh/UxmqdxxbMqwJ4LogNu+ReH0D1xSS8crMwI2NimIefvoRIiWqzmD3c5m7suowsAIVcdskp5BQC514sSQQYDSQ9"
    b"3MXtWbZJrrd2za9iEiqZSsRlQ2D+4jtHVDxZYz3w0ThnrmC+yfZrv9FWSUCOIaYO1vnHiIsBflJp83/008sp52foAS0dF1Cp9lao24+17nBnbXW7"
    b"6O7lHlSBno04Pp/E9A+gDB6HlnBrUHyX3k/G6LcyHyk0wOJcub7mPt5gOe8YMOQf6w27mdC41oFRh8VnQEeRpJQtj7f5pccQY/VRQkMZ6/99GDPB"
    b"Jljjm4pZaC6d4rdAsrM1t8pU09FnjbZGzu4Cin9FyBSIdLzbCneHr/gxNeWD1t2EwSnG24Hu7/32c80+SYioMLbEBSTPTwVq3++JKE9ops7BXMSA"
    b"VnIt9bXt7loqUAJU4BjqAD1iJKBkUPriAjJEPDeIRkRBPAf5g86sh5XNg8ywq0OQS3XxeDp54hoyVanl75OGRuNGSoGPw3DYGkFpq1KBH3jbo6px"
    b"HvkI7Qa7LSJh3oAfzOa+wG5I/liMoJQeSrRltnd+3vRH2gEla0XyGmcu/X0lTRHPcj0+lkXqXpK9FyY4Fvj6C5S6NAs1gWJiiURPNtm09g3rmFUl"
    b"rH4uLRWDns7P1yTSlfQUGoMHP0cQwOX/2JjBoHNvekxOoMBPAGlfKz7T1RT7Rg4B1t1ALXFv2NPgoqg3/YcUupUjJEB3QOobbps4cFRpyhSNr/vA"
    b"3i7AjR1H+6JheIy1XGEooMg9F2YXpjflXG0dLup5NPycEGXtdMKKcLR7Nu80r2t/YbADfdsy4SB5G2SWv4YhKZ746slwd8zkUaljJ7wRe1q1GUP1"
    b"bY4GLMJbTHHKmOEb5XSk7TlRnF3Vw9EEVjnEdWVzH7hIYGngaOVzDLLYhCAFAhHUj5p4v2OFQIvMakwr5bimBZiv3szWvWIMRm/GGioyfZcKcVsY"
    b"uyXlmUbuEZ5NlAQ1egiTTyvB+HY2w2VfWns0O5sAq3501KJhtcsgrlJfUmuR6MciYUlZsMDbqdwLDVT0b04BMYFBuux30B11JtVVN27hBsIvGxBK"
    b"3fEdNrfo3j2PL/1D8Vxo33hxStA0TK2jGR+WGCKpuIxvY0q14kTYXbQ2R9/TG510X98+FVujbtIZnjQB2vYwrfiFahryUJ5+NuGswutFeB2H8Vpj"
    b"2eEJvrabn/gHnwzoEXBdaxLhEnOZyfk8NZHjTKJ+1lIKNFyBPg2Vhb653+P8F5EM5lfikP/yCT6klDnvnIr95io7ZRIh94neJJsQxXHxqazRnt/S"
    b"NTeqNVUYqf87jY7NqjnpihmZ5+co/4sdEvlshxoUpN9R6kD0+Uxg4Sj6J4uVHT2BugO6E0WUbny8ueE5EADhhKWfw6DOzjaCGwh8R7Qusfh41c5R"
    b"hBmTvJisVREq0CZ+pu9v2s4hfmPrbROQ+v/OFhSGEFSeSE3mZdvMt1NWQHqN2FHYGCkCrM/6H3Kgz/4RYURjzd0HqHBPstWEgPgTjPeOlkGcbNS9"
    b"a9c5WqaSFSumjB1rDNpiFBOvTCMSaxgUVTQC1/lEG6rlvLPQxh4mPO6cudaDQAPFPLa6XJ7R5Sq0VL+UMXCnMKqgfpOIdqHc5aXVZdE7rAqSuXCb"
    b"7udDru6inbYKTYBs9T174gnoVNoy63Jfk7NREnueN3i6+xXSrIDRNeV+qeEs06U0n7dNDjQHe3fPLlR9vlDzcQJCdxhEFRy+BgQOBNg9/CrPaY4M"
    b"JjhmCWuExzw8/4S4V+9fy3kRLiU4DBUIxslsdyOHJuxcnsZEGpZ+QdbVjfAEC6yXuYr+VszZKQi3gJ0DD2IofWTuZf8AibF7Sk5bZz47J/VQhV1v"
    b"iXht8R9Lo7EWA2uJBg2wSpOSeNqesLN/0+s9EIPo/sTie5TMN7UoZCmFpU3Wp+lhLrV+ZZrIhlTeS6ybR9Sh5dCRsJQsX616VgN0jY1Sa38RxWk0"
    b"o7H7sGvG4iQvucLirn2pc5ZgnjY1zD1E2PdZZinENcyDIeAcdexFOpC7g9z16X7h5m0YqS3IVqNakqJmAKO/xxrg3BVVqow+vjFAH2ns4hz5xN8D"
    b"dlyVTLxyATHg9H1teg46AfhLGgRk/xw8SfEGe3eCXDuf/lacCRA7JxVg0iOCr26in60f9p4dfTfetnX0XzMnbiZDXTJ557cNYQ32RYY/u1zPUFFC"
    b"ZPLs3VEH2iHwqvXAtrzI2UafXWT+ZtbX/OJP44LUEnccbrxR4wcWn3r0E/1j8WXbLn1OL7zQ2G+YLATMiODvM+aO1GyOgpJQPXWDht/xOZT7YAl8"
    b"a5yHJ4ASUOK0ykAJtsix1ub3Gh8FbLc6PvwoBPTz9GJOJFJrLCP147jmDgXEj6zqbN7oj/3xhd/6mfYrMZuafKgy/Lyk135xQaIxmmXLK+iK+mmA"
    b"IFnGT/nLrE3X+Y0wDW+Gdd/Yd9bLYFDFioBAtFHJD/FhRkUHoYxvZ5LJ1LaeZwfwnjZVU7MGY9TBTS/9eeop/E5H2T+5VCEWYUf4YkHYej7/r4u/"
    b"nnhDGIvIawv5fIAhAiXRWfBKRVaSSf+Djl8EVPWranxVErC629dhncqHcASkvBIlolSYorMQSzNUli2nhKh1TlIuZuJL8sHtej5N3GCL+BErkQSM"
    b"O6gBkVaDkTl+h/NrllfcVMrgZ+PhoZH/Ydgk6NPrhjHCEMwOFLC3XvPjT16ifBQG1eOTGPeFeUMHMBVDEg0vj6wK5czCL7wWA6twu4OA8oYi4oYK"
    b"K8S7Tv3+yCWvjpVl2XswEsBuiGYS96WVm9uL1jWR7YKCnZjK0Kc4scg71hzf18aGzbegxJGu8CI5kmAEpIKlmcB1ktPowa/7wVAmbdJl+UDXIAys"
    b"EnSD6s+gbRFxLL/5P2NXrMXan8wbLrdfKdecNk3MDViD9IJyXdEFMIPriyNZFPoYmhkkLG26ZgZ4P7cBYTDrKeFeidsH9c85A8uQ5yiOzFvzjBfJ"
    b"ANKRqP+HrVcF90BSAPRnWqT1lnSOv9giYbcZC+IE0kaxJUDzOHBCznYjFpUbUuUUJignBqaUUvXDd7+6NAIKHIHOXutLXv+RG7BuJMraQOjEn52D"
    b"6ygz/TR8xr6gIPOuqrNoPnKPlIy7z59MZKdGKRwf+0Hxw3sf4Ln8a2iAdyXdSTyhYHxkiKhHEI8HgO8JLAaprqewaUBE804nl+iRCqZylBJNMoVB"
    b"MwTy8r7uCXVHrh8fCMgdSidlxTJMhAa4EOBqYkaUmrwky3Wl2aVNxKcY47Q9ebu+Q5v4+8bAO0rSthWuOEqs7ywUb2GpfbrjRXDHGA+BwTfXFepp"
    b"BbFiUOcJmJH4/lJ/Piw7Et7iIOrIA1rCj6/k+tySjueXEe1hLKttvpKx+XtoRErIzQ3oYoHFW7kRcJmFoM8N/ga+1Rm8S5Si8GCTn4v1DbRE6Tgl"
    b"vKSFGh2m1FtzLUBtgD1B1tcMg1C2WJCECYL6PNNRfaG2/0JxMJHP6xDrfz6XL/sOzZ9OqstUx0jS+xEjhz7BP1FmjHTsiUVOAhgiPWHVqONzItnk"
    b"ADFiMq+gqF27O5u2sybPx2bJzl2sDnfRENlJf4dMVJfCsrKes4EpJijaxR0JyPPkJd6kymRATuZjfpXeXkLdY8+2XLMfFWWck9U+0hWLg1jqAtpn"
    b"Zf84fRy5EEpLT4+mNGDgH2r54FJJIfCjMucw0Rxts7IVXpVW5yI4xHBrp59qfK+yVKEKIvI2/F3oFdZ4AtZQ6v/qtL2NqqnvOQ44iNPXB1lHGfvJ"
    b"s1biByW3EzDINWY52WXmYamTXO1/fUdtTdUZm4uHXPq3Gb/0Cu+vnjPx3Y4CHbTET2Vl8yz33QVPzU2mnx6SifwZjB/uALpUMlrAxguI1sVjb6ux"
    b"P7dZlPaAr+QNgdgEiQSwJQxI7AxYt8GYmMkn6nsda++SMxyYHgqr9ORvjH7EmtNwnTp9KaIUVrGk9u2VOgo26PMQTqahQl2gkntvJ7tJFXtoE6X4"
    b"/KyG0NfShFPyMWvWxS+uK3DdHYQYP5L5UVwjWuQ7PW/2rkUPXMyzyu4Gi359YuUKoucFTR1JPP5OITvzNZdYOHi217K8rxa1Clq4HPkififl0F4R"
    b"ZKgcFQZj4FdBDKoHCxcYtFKbbPaZjJDMlAkeBmulQexEwlmthNMDiy5UMZ10kouqk3H2H5/lNfB8PsbSqS+zlQzXzgs+1hoVBIKG8hA9yh+P6mPu"
    b"o42drSUxUbfG78ets1jDzkBLxm0UTMNyDfH5FNQHxtZYyS+XxXtADUNFEEkIke4mLmYMxymkp9GyQNL6o6p+i3O/wlHvyiwG5TtOKo1U+M8Sv19X"
    b"KUQvRloVyZ5E81TRSHoiRMyt7NPx/wnhgDuZM4YVGIGgVjDd5ryVPIY/ILiDoMsWonsdNGO3O5vh974XCAf3amwQB7//n+0Ung8yRqr2dEs3jxEm"
    b"elMsPCix8+2FggJxLK6QkHvZUnn2/PJ0QKOaA1htfwoCFLfcb+tK/a4er1CFy7S1LUe4gZw+kkZyekKh0Ek/Cm0/1OF2fb/hENgOdNZbOwJy9zKd"
    b"LZo8wBU/Jg4bKMIf8bJKdcx8SAcXB8bzy9x8zUAJ8x9bjIv5NRxQtdDM/wIRIs8zQVJCDGaZSkd9FBuTcmZGbwN3D3UgX/8gg+1guWQunTvfPp2y"
    b"zLBJ/3fJzuHx3yQRf5aMW8ySi3OVcPVW9HS04cirAyS4ngKLvp+MoxLtsqZtvA27NKlka4uQO6FpdmUPub5tQ0cELvFLfVR2Vv4jy6jfKJ4/JaVx"
    b"zHtQn0SbG8Z/qK9ZmKpvsMfnSadbh+UdH/FEAPyZFFYuJdjQAytAlKoQp+rGvwAKrm41voANgPbBDlkpuS7CaSZfrYEbqFoKPEvJTwsCkgG1GeL3"
    b"2lDjM4Nnlo7PQ2jYAFqGmGZ2mbw04l8MSAJAcoDPpf5uvhxEMB1B1wpz0xDNp9oJJhoBH4/hEEmx1Vvww8y9xRxnRnpQDwQPw8ciAYq2p7yU3/4C"
    b"5Z4PyG4Y+NW8xKRnpiIxUdziIV2NjDKLozE+jPS9LYgjnQWzWSlL9ZX70VnGSuUpRm8MCJxF8u6+6bvawQcm3xRbjpGFU5aWm2Hnq3tHmKXrgtX5"
    b"KorXrGmQQ/WOJ4xSFZz42xU5/aZqK4w8hY5ZW3QIRnjhXjPqUKpdqxB1auy+AnfmmS/weNxIOKBvKVWh64+2jeWHX/SQXYBWvjE/5IYIoYS87mfB"
    b"BhghTYrQQ8R2qp6Hvxd49yVUnS13ckt2tdvDou1JbUgRR0ehwG9uQpTkM2GvFSaR+ZJUfvGauSimIMOK60URVkhClJKoVKJJTliAOZlzh4zfnlw/"
    b"pkHDgUfPhEdrdHsFIKNai1kUlJt+yyxQ9a764WDY/GaATdDGxhWz7FeakG7XrI7H3BPpmRwcuVe/hlT8+T77KgMCQspQKIkw0eQX7WpsiHpllL7i"
    b"Pq/tHV6DwjW0QGb5y40WJB8UPbNtwan1S4jLyR/RWF0zWg09IlN0jDKviWM9Q4FfSsx5V9DKYRLz1S+yL4IlY3VHkZsoR25WL3546LtAXzLF4tHP"
    b"1ZR9gA5kaqe5ahkFn0e0ch1JTN0s8JDZ6SLqLTLZ4A6aNwWHr+gZOtRfXG+vrF1VmJKx7Jhpnjood5qWUY8aSf+76cHydmngfYonMOWOEuq86d31"
    b"+bTHx2/k8n52/9MD8U9LOBP6eEXUmUAUTQAZ6LIsZ1eT6FCDIxg9tmKhEdVSegv/5qkqkC0gQrOOSNjzUAdPCCH2Rnxl7PNzKRw5Ga9CF06j7nK2"
    b"T9YplbrwZ5xseTQYFbQf2/zklYLQHsKNmOHC1YwZMXqkYjISQZrnKskvMuQFFHDG6KIyvcHVhTQ+7uQoVxfEyoGuh0B6qc5LhwfK1rnoIg5121Xr"
    b"dvz/qJiLX85ewYQU8YqKqVKXVqsTJ1qv3OHJlJh3Ki0mqZ2+oNKPDPfrQVgws3fnzf4fb8o7dmp1Z8vlFqroj7bdzs88qRo9eIX1yXBFObACb91i"
    b"DIFzOQmbYuzqRCbJpNBykFoBOCaSmcutwkUw5mJyQWuMa8nkYNL6omMZs35PBDYVv8FQJI2K3yVa827aorlpbj9p8YkLJdliLh2e5nU8mMWSV+cr"
    b"i+9IiFc7ExQv48cFTqQaqw6kW4kQ2x6ybCsKoJGd9THn1DpYdAaFoZwYbJV1Dqt4URD8Si4MgaUNE9hfCeyAp1XyxNfjwkrmKu32hzK3JkZyIM9c"
    b"xGni5OhoBU+KSKkuPkz70Uooo2dRV1tZCtvwsk74DaW7oPSeAh9NEpHaCfyAYGktdwtyHf5A77BCG2s9Q3m0fMGi6hpfZK92IISXYmGeEKXxcqGK"
    b"VUbNw1I+0OeVo4N65kAYO7NAX5pg7DKLH6DeSEGn77KeXsMeU7D4AfrpVnZDo3W/exOUA0Oz4dXLPq5WaF4sd11SdT1mC3OmQG7DXXNaV3xZQTE/"
    b"LI/Ysmx+QbCGHEunRTVV8L9sYqyZr1W2nYelGqL9JWBaiBPeAY2nXD73rZkfuV6QSxNfdRRsishc1qhKY6FngXvyIQOk8ht6/A0F3JiwMNTcJE/g"
    b"IBsX4wo7pOhz6CIhzMCQ1H1P56fTZKw9cIDtipvmIwK4Ry2c07n+loeTkXeEpJ7/iDHPQN8p8d/88XWdd04qeODrHaRlDaQA702GEV5qzQB9iS8h"
    b"RvW1eNtvAl35CpjJLjZPk6xLRgkOZ5Tm8nLtbTZcVBByO/dXLQTraeBd3gDKKpQGftP6TFjEMn7xSbGpp/OsJlpRL+nk3zKjBbi3vOxVovm7iycy"
    b"rXSVbgyjkPI7R83pKc+9oErNvGhEqSiBFvFhk4naeGe1jJmnMS6WLTzK/MTpC/4/n42x34V7r88KA9NPeI8/uLqFcKxsKVmt3Hcivv7Qfq0GfKc9"
    b"cdy+2OBBUU5NNatr6Ofhh7defO6XXVAB5wkOdY1mEraxS4wHzzogQO7fWKzGXtfGaOadotcf3Z3bw14z3IXobeVs6D/3ztfaqaFxI1KkwU6rzifn"
    b"Bd3OoW0pQyb3gj7yOzGlj6iUNn4H8VqaBWc7da/xTE7PuVHEqtwETceYN9hS73U3c548K6fDykD05+SHGSR8uiqUx7KVxEtT1YKY7MIdTQk+GrJ0"
    b"k9XyX/pG68tZ3I1wmNyCW6mBPq/ZQ98Vwvz/k34RVpxl4q20phzmymu3oMbbrK1ID5qutbkgNSK3NDXpFyTWOGiPcbe0szYEdPw1OXd2bsM63RoE"
    b"gf3zslSmDc3tyQpL5m7oig5BMA6Qtps1jZ4SDGhOdCboxSo8isKwYLEpkJXWQSYXf4x8K72GxxqmihulvzFK1oDJBL1wOz5bkbI7Mq9LJnojQ+hx"
    b"1foKF729cVYi8bLcVm020VWCFKBusiiMWPY4Sq+MtP6uy8gDhb31XXyMSDkPfKRIZINip1NjRHBe1uE13EsZOprJArwiv2k/roo38tDUzMHKTS3d"
    b"GgTPR0ZxbNXV0foba8ljJPpwN9HA1TFkht34Br2y4QJ8f72GQD1cVHFFO6c+7OTZWVSPmw/fDZrrN+sv/cxORhDNpnRE+j10hbG/mD7ED2iQpCvh"
    b"dbcn8HTqZ6DS/ujzkF5Wn5qVif/9fFUL7OeeVgY4E4frWT7PmBXCZf9AfIaozb0lrL7vg2ZF7sPf8BuUf2jHz99kea5C+KjW3DQfmaCtx5eMJh+T"
    b"/MZoJr6cb/dxZHxXzHtu5B/OpRXp49pua5cbw4CYDOEQyfanmG3jlndv5gSWCcgp3ye8JuLV8xRsqO33R3MSM4PWbivmO4QI/YEKyS+IjwQOwcWC"
    b"0HQLmesDlbiXOUiVkLXwihwI4Bt3Zvh3NFTpbJTakB37jXXuJn3pUkOPI/bDg49UPcGwjs7Mvfg5QFgT0iaBFVlbNArj3PVmDtdJ47zoX8rbx5HR"
    b"w0nb5zjq2ChnjqzB5jItmNz4kN3KID+XjK+4HV3KqQSUKLN+yh9NjZsfcSvW/BE3wxcH0DjECqOKECuQH5T5KrHCI3AATCOq3QGolSaaNO0gt6KZ"
    b"m4XE1TT+OO+MMSlL8OO9WAjv8+WY546lZZxnBHzfs7Jm1TEINeOY/hdtfBD5hGn+bOgLttu39iWPhlyU8HD9kjVHjgkb/vFAjq9NG5Ey2/U3l2PS"
    b"Dt5bZYN7av9K0gno6SsbSf07UqC1o0lKKjC9KK+OTxRdMXF56kUPVtkpCICdfAlon4l1k8dloEmOBbEhcgui0kQh/GK9MRM9wFiKV8TDDPV3ngm+"
    b"wNSxZY6BxHtnjas1f7NruguumshfgLXpqQiTSZClVBm/RV+H5xZlXJP5255uQ3f8wbeczB2Z+ZPtrVglAoWwA7al27C3Yaw/ed9c49Xgx/9X67NL"
    b"sA7U6JzLrzotxYvjGkdOXdayDj+fpBKC0KWNZCr5vfx56fcnNMbUoFd5/h3SI4z1t43vaVNnQLFz6ucbMqppcfOi2STLtTcHPd7N/UeYue6XWnUP"
    b"C/gJlNCu+RsY6yPy4dpeO5RwpB7ouGVUBO7IAwLE7FWnVCNefMTFLwalYb3VSBbxlnqjjgPo8xUtjNenppvVMfeT8ImpJMgabfVYEXtmpQsBywD0"
    b"0r39z0Juz8TpjEp0nWS+Wg0gS0JvOHMzYGiRzxD25jD7g6kEeRUv1/X5QpmiytnOfQV7AuEh0NsaqyRPk5v0MWCAW2ZKoLI0fNzRnIIrhpQfpIxO"
    b"9cWxKP/pGs5MnJSQ+rx1eKE2S819SwpLU02FcrUDbQy2GNHEOaXdqYSWcvNh5CHGDnsAoNPx7aTN/5/pO5gY+VhM25R29ZVjub3MV8Q95+IH5zgG"
    b"GVw+R5MmjTpWNRwHEqX9hA1Sy6XzKCwqapM8quTr6DpqTkMFanluY/tPn0Jusd7KMcpUmIWxQkg447VW/PB5V56rNip7SOs3tbrUgAmrCLf3Bz+0"
    b"zaAlHcwMH502S0TOMzDxYvw8a9VbeiRhBHZzy1AXhQcd/c5wmMW99o5pdXKIgdJWdXbTzbYiMpfsUMsiskq61o9pMC4YtM/A3PQSk8CRrg4MGaLS"
    b"BWPVk6yivuUEx1H98Y3kmN9aN5TRSxoLT3q+LIRkQ9b4p3CztGdBB+PNuFFKqawGJgCg/8OaLN3t88Eg/TJ/vkQm4ilNSAQ6sQ+ORjuk+f9rbyb3"
    b"fM3x41JpC4EvYbN1/YG2laycBUjQOxXTYPwa2BxUZrS6OlvDmHKy6JyY1NyuccLGISfKukFsPQw2wYp+CnR6KMHLxkBhtKuKsx/Zp2yxwC7lH8sC"
    b"n4TshESdzT4AbWzIf4v/nQMKl56aPmnL5iymBvnW6gEnnwYwBds6ZbNx7qVv6J8Gi7wzA4mYrdvC+lMeqXzXKZKmh72qWMb/yUi0coSHXdhoroVN"
    b"yk/LiUYqDQIiz36tq96i3ADPV/OywXhORuzx9WYCgdSG/QjU4PNYJquOiQrDhlIeRCdi62V82DGIpdbSbDvf3Cd0HjOZRsmV2M+07lVDl0WLrNVK"
    b"6dSbhqDWBkUFv/WGOOLoSUbsvsl07tcddMb3A7GuF3/joUYjMcqTQtjfkeTpEqUBvbtHtnDjS0BwWmod1Z0LfNntJYU+zBK8TO2ll92MRZ9mrsgJ"
    b"nctOcaLsSNIEEXn5OC4e1O/G7YumWhJx/0+5KUXl4gIIU1xxUMMUG9wGxPQ8Lbc6LVpGoZlbGimMV6/NHftgun6PphCyu2E2y7I/QJSSIJC4MB+/"
    b"ShNxuK1khF1IPNa/atMM2h1UBJHzyPeRxZJ53U5+g6ioymyKIeSOPJnWP98AIbMPCTSKamUT2XCSxBvJCYEMZy+YLjp2EdI8QFQIPsKN7ykTdI+m"
    b"hyZZk9IiGtRVKB19nSTvgHdM7fjznWr0w2fqY0Vuncl205Lx9nw1hGunD/P+1mL967qmr/UbJXEGvIifVuB6wyy/j7xSO/eT4zNS0qTPsm9jdPP8"
    b"ZHj9Q2F3VGq0nDq+eH7WZmfmt602oX0hirwcCPqINlJHkPitGlc1HN0Syks4r8dRtH20+kDJFVd3qECZusTgnZtkEBxTaexBDJN+O2FRLKt3e2HJ"
    b"m6jmzLGQRZII7qEoP7qXyWwotP6rJsP+RHOZlWmmzedpQTh+3NB98jl0dAK11unXwUFqd3fhsyTDbvLhs0Jtbi/LPfXMkgbOkPkP13cGNmGREodT"
    b"2B8a+iU/XYPVujyt8CEQH4G6AeKtFfcjPZPBf6iF9FH9RjSlA5Vq1mUdGb+ddsRvuNJkEfXu7QrUgofaJRWY0z/01398Cpl/wbhsSyoO3emSnIrY"
    b"9QYp8G9TTG+RXjWpbRisurEwcSQ2Mgdwr1XjCfRZkSD7idlRJgrUqysHAMb8RKVZi3M095Yg29zYIDFXYxTV17Cef2ObEYP0wzLXgjK6upwKgbU1"
    b"6jWitavcbqaftzWFmAE4or1QTbBLGSumJNyRYjzjgZU8oeq7nFl9o+2fSGVt5GADRKZGCkYBolMdg/OQQ9/sra9xTmW5SQTlCM7Rx0XvRXUw6yfW"
    b"Hwt3U1+6/OI8KTQSOoSVw18wZXXfQ7tn7MjnHltE9SGjBmTnu/lEjflLRwK+METq4Qdy53kXU1A/LQwHfojdJrd/FW1AE6ECbX7Q3ZJdxf3pJEhn"
    b"6ldfs2ZfeYWBjoBA0ir3eKYx4eXnfUteH36ftl0vTfGjpcpA/zZW/L6ECUlobDO6R3hQ/ZkNC3n5GUXtWjahBMYrN97cWIbdBDGZyBWLsTiAcD39"
    b"V4HgX9joTOouG2W4ThvkdPKDf9ngOxg+vapW3fDvEzG6lSGZE1iUqkBy3Dd+VFJ0irPjtFHdvJJ7hjCC73fYzrxk6X7Z/0N2zDvXu7C98sh40VEo"
    b"+zUCb4O4sML51HOf3vqFL4OShAZ1WvDGQyqa2QcCM2zEn7sZzZHgdpjUCbVOKWs5IsOq7PaG7SNqPI+2N+qmWugC2yThd72fQokWTaTOxyg/O3AZ"
    b"1OcSD7EuXJ2+7d0Ss6WtvdWwXZZvEoGmbzJgj68lwXnOmGomRY5fy6Lz+9xpxJtbhAQvV5Tu+thWdxuxfrAWZtHadrm7zY4PqfeGDxGwfkHv2AP2"
    b"JbburbzKZlIpgRdoK+eM63tYahneDsB2/iTBV1aNQcT3G8BH+yeorTp1lSg4ZMSTk8XNHfO89O3yQ7IEehxcncy/1au+YcnLRVSPi1qYeouNYXVv"
    b"kjp2KFN5dQeTOGqO+deIO8ivgbRzakeNkxiuEXoxvOBjykgZzEBdaDkBjLlxlAGnQ//HKMW3mXbRbM9jC56i7UYvcoIll/QLiytXsAA1XE1M/xHT"
    b"c7RZyfGOkot/A382u1J/iAI0iPku/IlLFovyS3j4FhrsQIpyW7cjfdz4IIQuWK7BTnvoHXBqsO7DhWpVT3qLyk9Zitl46qwoj4bBnaw5CW55r+QN"
    b"nienKhG8BNhOL4OV5T+sNUoU7rXa3PnaVE5X2tN625XMx/IPBoe5pTDBs+mGz1NjInWNICiJmrXWcbyoBmjkQBff0Ni6zzfe6SPpY24TB74dbcmP"
    b"NCG5VaLvcyIMaFuJyPMn1+sSVDYgx7kxmP5Db/GG9F17QW2ikE/gKfHirUkxvrff4wah0QF4al2nY56CrK8ivDTb4iYEKwW9aip32jxScQ/JkKyf"
    b"8GU9RMVH+iUPhyXiBhQ9d9ZUNL4IzZdfhCqNcMJUEsmkI7XZEyTuBHM1SdZ+lsNjozn4Grz59bjCkcxVLtbVNfZ709q6RrzXZrttW/SL7t74lKrl"
    b"Nz/upWv1qzjxS4TtrvFmoGoQG/Q6d51JGtQiibTb4V7nU0br09YbPW8C/pGi2cMgb6BI1o3ky9D3kCO+SREF2uYHvtMY3TSKEkGXeKaW/cOCD3Wb"
    b"WDGfns1MwXY3v1sRk1Hj+5b92e1rv08q1/i9EPWMvelGd0+TFwjP8x0SmySAdy+nEWDs3mQ8dQeWj8wM8lj3QxzOkfJ8sBpdBEpZ9bsphbVsWf8Q"
    b"lQopn4rTh7UFf47YJpQezZfKh4oqMf2MZv5Wa+mBmc/U72jHxHkYTZbIrLMrpd2ZuYWaoYKnJgNlWfcqah9076oI/UycMeGSmSCO1fWhjbefReRt"
    b"jGPV64LfscUXFiGbhxVe+fi1v8+h23t86GMA8ujs71Ko0HIBZtGkczgsqlqUFban1kjHnNjmKBbtF72W+CITs19VQQaK4qvBEmnlBvuNYJNCez0q"
    b"gMfdgpjz9JISA649jZ2K58ntP8zMyGi9eiD4gbQ53znK/lTREgWtlO4XN6MeYy8TyAp8qt18MarZXs7q1PY5prm63pg58HEGyZz4gvdb2W1sUiG8"
    b"IoMtK/wyEqUClVeQ8RJQdxu9qb7vu23L13RCa3sVU3jTTdd9ygvA/K9xjEDjt0azB/55hD17UUf4LGCRYhUsZxwbr7xe9s6SzqIo8phCdJyWV0cy"
    b"vzxfXNeC+Lss9awXMfijtQA0PyP44IfYG9gdLLEqjkcVbBL3ML5Q5MVBx8M3KqaXFOzOKY8ACdnnsWb9x80nBjMc+MRkw2LNqrtlPfU/wEM+AgTl"
    b"8FfHtXsq51ngRdiVQ6rFSOGgVPtLxjMO0TyY0KDsYxBJiKC6axAl/PZmWUZO/lHy2fYYDAUcWq57V1Oi+GwsmS/Rb19BLKQquZAt+cWn0Lt+etmR"
    b"eYR9GCMN5FkNO6sDEDnYn/46mA9Co1l6Qi0Wl8wcJ9971CYX1ZYATFw7/8FeX+gZCLTDhnwMUyIX7lR3QJsstEPI0PrWf8S9aZPjSHYg+D1/BStq"
    b"uyKieQEgwCMiI2vJ4H0fwbM2RwYSIIkgSJAAeEaGWUsaSbsmrTSSaW3WtKbRaGdtvuyX1lFSq1vqNtMvyPwL+iX73B0AARCMiGr17nZ1ZoIOP54/"
    b"f7c/d0wT8kEOC53dvR4G1aJQ5UETbOj+tPnY2a67bG2pNTpg0hV6k/q4tVhEH1Z5pjLtlPL1TXqtrXfdnLIvLTOr7rpbbDPaIN0YpMu5aWlUuC8O"
    b"mmpKi3Rm4EyvK02uWwt32c0WTB1/t7Wr10v0ihvH9vtWe3DQ/Mx2Mms9bqL17bwVbbU7QlIAk6w5naVptsFnhXJ+F1sVMyN2kVOrMpMrjEr5aFQZ"
    b"Lya9Nd1c16hUhhaG9DAh33OJ+7xyGMp8e1a7r9FSYdDW1HSrl1ULm80jWC/jdSO1byQKSnnDlve5Qy051IeNfG/x6K/UtOr95sALWX+0velVK6X4"
    b"rEH3cno+Glbb2Xo2rFOpOhXucb1DqS13Kf7QBjdhuWoPOrvsKNXvRNTcnO6kermaBBxSmhcPMT4XmXPpyXKy5IarVjae90dS8U03kY2Oq4XVqtHe"
    b"AWDTQSfHb9vRWbwa0XvxSIOqlwYpahGr0fMk1VpkM5taMyJGu7NSbdnP1yb8AwditLpLHuL7liZkaDb8MGn4w+V1Py1q47LSSvV0OjnK6OlULdsU"
    b"7+nxaJ2J9h8Pj5XOw0Nz0MvxA7k2XWjKJBxJlAZhMNUWo/J9vwkcXq9VRkJpQjPdfX4869TTuUYqqVD9/KwnF0c7lEjbzulq+74z3oSj/vyoL4hM"
    b"tsIOhrk1Ex8/zgZV+lCsDZasvGC4anzBU3pyPDp04rvt5nGmsO0En5TlcrRUmq+aYEj0qkU5owzY9FKtUdNU4rDKjtlNRJeanVZj0K1O+Dk9HdS7"
    b"811Vzremj7u1Ts87g/6akjKbZVLOZ1YFZsXUy6Whf9zgHjKsmq40qutBlp53N2InMk1kV83GVGgnphP+frWaN/fb+WMm1SjNO4dqrRzlN+Fmcrjb"
    b"TFcHvbt5jDTDi8pDpRweSvVBu72gU+Vso9kZ1jKdvtaqDFu5eKnLsotqovcYv7/3ryt5uuNPdsYPOggriuqm6P1W2TLN0aj02Jox6Y6ktuvMRACz"
    b"sJ+eZtt71l+Kh2OVwaOeL1dW/pjaqmYeNDnzmJrlBDWbDce6+Uq+2q/Vt2l22pLKs2Kv3pu02sUBUGmSngzWeXU0lLhlLNqLCmF/rDmYLoVpLdKv"
    b"UXT4kCtzO5mqlR5q2VW1k2yIwrx1AJLNjBLqhGttZ6x/nVpWxF11uDkw/H0pp+Xu693IeNAdFR5BSvMHYVHW6pu2OpAz+5i451i9og8KQ3lb5Qf+"
    b"vgBWfXQVVjSl2KnQY3+v2cvmpNxmvsyNq6tao1IoTAe7Uoze7RYcPRhThWV6wK4nq3I6x81m8+4wmlp2CmqMnkeqvXhzeHio1rbhBaXPRp3HbKHB"
    b"3Q/lfK7TbbblRkRb5fsRPsrpsdR23ik9tNVYNZ7tyMsmPypNG5zff4i3CmE2M+puarSmUAs+u+pokbrYnKzqj3Rb4jS6rzFTPtcYRhaFXnmf5QtZ"
    b"RmNT4Q7bbmdBEkmz8HT/uCyUBGEzSNVTrZjaFQqMxgnLVrk7V3Pr+XC5l/q5fm24GixiTGRXaqXr94O4wLQXqXUyFpMWrfAyq4E4Z4caPX3MFWt1"
    b"NV8d6IN8Ksu1c+NYJDJaTrLr+kTMRdfDQ3O9qkTEcOZh0u83Kh1Kn7eTdLxQW+l8Y/3Q61bWj7XZetfKrIfjen0BrBETE/uDNgXbUSvL5XBvJqo6"
    b"mMz3yny+psuNGMv0I9yku8lPJyovzbTOfvvoF+5ltiGwvfKgN9iv5sXGktaZVUYpRh7YRHSubumB1Hjcs9Hwft2paNXJ7lEaLrtRepN6zOhCgdXa"
    b"9G4xjm1Saq362OgkptHE2t8cUtlORY5MH7hoVanw5UZUqVQaYyE9yHToHp1sZ9Natz/RJ/5i/IEbdthGnplTDyN2JMXHkdoy9/iYKWW64MAOMmop"
    b"zNC9Ub2WHD+w/L3ay86z0f0wCrpl2WGbpdUsly5vOplkKifNZZHrM5q6bzzW2u2hus2M28vprjLs7Kqt5WaVG/QSanTbGasDaVdlB48lunVAH0+I"
    b"97JbLZssapm12kiIAr0eMrusNGMb7LrKcxs1lZsouUlkNm3uQaAprHbQ9qVMVJ3v+LiUqCjxqdRQhsIweqi12U12PUitB/N8RE4OB0pqti7L3cy9"
    b"kqiMKeFREzZajWWqq0FnHkmtikq819Yrs81ilC7dzzbdTTiu76s99jCo8isuW2LEwqrQSS7URWkBToMqxMv0PJUtPQ4yu9akn06V03q0GxuzJW42"
    b"mmw5fTq/7x0eF+HUXInM7/c1f2wRDY9SM36+enxYxJRIv7eM+SMUN1OB2dcrTb3fg6ooFPjDsphaPCayzDyTbHRyu9pcXLR7C7mSqLHROJNNp7pc"
    b"Uc7XxPtN9kBL6/rOX4jOylm9M2GF2sP+MZYpdTPCdMunw5rSjgmLkn44JNT9Q5GTZ/OYPpFmCSV9n8r0Z/PWfXWdmUW21cxwyPsLWqEzZUq7tAYK"
    b"ii5UM6Lw2Fo9RObTcrHd6OUzsKS1Otp/WY3ynUalfAC1kerlVwnZ39D6dHScyg6oyqpcW2UzqjzKKcNCWkjVWskeu5ZSsWVB68a1yRw4vOufUuWx"
    b"WmOS5WJzUK9oQ3W9nI5zci4xa0iMNI0OFCra2veHcioSnXZnGYmXKp1t/DE7ZWN+vdapaY/L+KySLlYH9XRtGuV6LYWi4/xst8qJmV2kF55vVbk/"
    b"XCh5dTpr9NeTPLs5hMVVY6YPNPkxuUxsUum5nGntcpX2nqk1pg15UW7spnT0IRZ5LAq9x5i0Vou14mhZe8iWd1p8W8tPO0zpviR053VtW2pEZUZr"
    b"d1ZCL76Vc8wk0xPSUl1PPzwO+N4ina3llPmE6hQy0mO3OkynU9EW+ohwauKnCuVE/1HeTB5GcTWeqWX84npM9aN9IbWtzuqwLvWIfzpIJMpJNp6N"
    b"rh7n1cfynk+sHgu5BTNv9atruZ0ssnQ13j7MyssyL5dyCZaqV1q1Yj2fiS3CMpdSh8tkRtEKKz4xLD/AYj4eto1ZrF6n0F5kNqmXxqOmDsp/xCj3"
    b"YaUvLPoNajPYHGK9sZKj/atWYqcCGSy7YbEd25bn6krt8/5yQ+CVbn/2WInO0o/tYXo1Kx9kTWiGZyNqxQiyuhrX+SiV4jP1rMAO8/7JoiuntUmY"
    b"7k/j/mJx7I+mNpkO06jlCt1CDZalKMQ3EZgXtymMY34lwbaFySy33YW7CfAjJ/22JBRz3c5gFStp6kaqtxe7cau96cSj2cdxNqZWIlQz3VPHhbnC"
    b"t3LbjFDTcqlSsaeHe9J6oQ4yLNMGtcmL96V1LJfYL3Kz5n2rVIj0wJAVClSXXzD9ViXysARjg19R2iB7rzO9SNX/uLmvcdKqv2gNt1ORqfiTpT5d"
    b"mAqD1bCbYKU+v03Em/yOVfaHVnOVXFQe1WyuKOZKm/tDo1WJtR5X/lz50a/sy8xcr8nrqVxcRzPcoSiHF5LUl1O80O4sHov3xYWQXCXqTeY+3q7J"
    b"hW27NYvsWtkou7qPqw1uXOBmrVxk1I/R99Fh856v97LxKFXT+e1yHJ4/pgQxW+rvx36/SnP9QU6YdxLCIcNlGrFhcpFLc0laqKhRmolofmnSrrMS"
    b"iIxufjqe0/X1UL/nxvutdj+ZHNblsrzaDcsbPxurRlrj4vR++7jftlk1PFOGoM1K+/vcqjMf1KpSfBNNFPj1Rh5EW9mkmJrP+c5DvVpa99lsIzpd"
    b"FuIsN4jPlq3kulKNFtMP3VXiodLpV5PiKKX1qsP+4eBvhPe1Wd3fjQ1Sj7tEspnU8vpsw9bVVH84Ko3ih1F8uI5varG4f9vTYvNsbxhHfLeQQKGW"
    b"e6xK5TOTx2VzOOhJg+0hnpfHGfqBpQ95Te+PJtpw0pdaWoeTZp32Rom3Ri16LyQe/PJu0U7XlcasLYUfm5GxnOY32U2hWapOps34RvKPunGxFc3O"
    b"E4ONuivR2XG2oNfLbLymFfRZhwn7c4V5tFpaHFp0flO/X7YXs/2MKg5XsSxbfhhM2pmKkqAig2yh2xAfOz21yqUWcqPW0GddPdKV/f5Z8T6zWhX7"
    b"nW2fv1/s/MVpvh5+iEwS2Uq2PW0PK4nluqOCN95rjAeNtVzaZYflHDOPbQeTCUvX1rtIY5aKJ7KgSASBGW4iq/2wlp9xKbZbawEdZLbJjdzvtKpj"
    b"Tq9RpVEnByhpLzft4YqnIsXDY4vzi1y+nMvMN+VxpVbPUuv7TW0xVDWhVimU75cdOSdN15J47++kJqVtL7bfzfzlzawOGrJRKk0LvKBW2/yyGlN3"
    b"IMSjD+s2ABGdbJVFIt1oJyfUZN3oNCjhoTsBV385y6o9pZBfKCy3SMnhVbc3b0XoMB9PF9AF1fHELk/FezE5NhyMIqP5wyBcWKx69wVeL7fTj/fz"
    b"Kjeuy+y8OPVzSbGX60XG82SicN8XEuE2XRCWgwrYBXW5UwDbY8qoEl1PFQdqdbka16i4Fss/aGN6XavvCw/jRLQ+ZCaL1Xw56+fWnRUfTVG1h9Eu"
    b"u+K72dUu205E4oWlnu4rLDWt3At95bGT6XR2tYfiSskO/OXpmOOZ1bJXUv31Zvtx2pxGarOc2qUPJZXpTDdahWmy+basdid0q8RXS93sRh4v5Hpv"
    b"M00fatwiI5QamVhlW8qzA/+DltOnrJIt5YuryUEpjRYK7WdmEX9kN9CH+zmf1h/941iGUat05aHfynTSu7h6ODxGRarJaKVyl39o89o2mm41c7GH"
    b"+w0Y35nReFTsN+R1Ls/q7FqPc52dmkOfT5GLnfiCKzd3PVEfLXdMNr7vrOePjZnajMglEHWHyZIejYaZ1v2EYvNVDtzk6G7fLE+ns7VSGib1TC03"
    b"26N7PPnIdjr0zwoMuH0tRtkqMr8oF8L+crm1X7eLWintT6X8E7o33471UTspt6u6PmRkVq1GZ5OyMOyJD2O1WH4sUeGo1ljr9S0l9kDYttqzcqzx"
    b"UG3EluBEJcazanMyCK/CuWblfj+u71eVyYxdCq3xim7oapoSGvqgl0keUhpbbCnpVeEgNiltWuzul7H7Q2YvFnOJdF7rC5Eps2FFjprLjYSs91r+"
    b"YU6bTRVBZQS+UI8nS23pMdJ7SDbanUa/k649hJfpRnmX0rSkLiUXyZHcplqHeG0fLvRLYy3zwDRRJls8MgDOyBakWnwZK9x3Zr3KYCaPEjybTY/W"
    b"ne46I8YnqVVTzw/AcqpN5pHYWmtLieQuVwxzyuJB7kR35XGdrd4XqfC+FU9UekP1MM51/Y1IaT/TS4PU4FB5mHfr7IHaJMvZzqQ3Kjw00sxAmFCP"
    b"+aU4Z7qRRe5RHemCOComYxnpMKd7UmyoDaJpejyKr/VyPbaRdm2pzaJbctrCprLYZh7X3QPKFOt3x3UpDUZVmKvV+tEVT6fYTZouUjzVXXNlcUOl"
    b"M4mMQsXa7b7Y0XPD4fy+VupXqzN5AAp6mO1H7+P5BBVPDyfDVodOF+uRgpC9X1XpYqRa0Mv7lrIf5itybcBquel0ukOftUxla+wsmV3l+Omy2l/r"
    b"lYkyue+0alrPv4wvp5VkV4l0QWjkVCkj1kd1fyzb7e/CXDEZjiSZdb4Szcwm1fnysbWvPJTuk9ouv6cPEaV6XzhU0uCSHgpUpb+PVPPF+Co186t6"
    b"u5ia7XbyQ/c+s8/mBsWK1lzT6YbiX7P6OtvVl+p+kI1vxPomz82iYOPNo+sCE87so3RhP5YPmQQ90TuVpX8Vl3WWKe31SjLFqXmdidd2h/GuWchm"
    b"5v4HuXfYT8u9ZDvZmJbjYpRaViubRh/ETkqp1sO15aE1Tm7muWm7c2BWu5gaPQz2620rUeiVKrUeulE7rYkbLhPvKXRVH0c302IyPZGZWr3s75fV"
    b"8D4nJgR+CzKml0xMJo1CK5nwi52RtqO6tLhOxg/hcS28k2uFWoSqxnNiQ7tnDs3BaHe/Xqz1EZPsLaLcYyLTL9dnmpjfM/x8X1Vns8dMZ9YcdDri"
    b"WO3Uso3OtvmwAnXeYfe50XQ7zG9jq4FWpv3V1ZCh0lSU35SXldQqWlpMh/HscNbtxNvl+HC+58V0SS2mmrtJmuH26NDyYEXlH/KRklzPHHq7Vm+f"
    b"nSa2rXCNflQec+HeuFOPVVhpVqow1IZOj/3s4yidqY3APeA3u1laVErdwo6bxfKzKTdL89RwuqSazdp0tdX9zHpVSNRHa5ZLZuNcebmTh1OBqjOp"
    b"RCcZq6haKa+3Z1F6upv2gA8HDyKlPsaG+8Oh3lu3wc3a8K2HOo+OLZeicvRxsDg8TAq9IlNMq/nxqPcYLfvTYBjyqbleTK+iD+2olqZG6/o6U9pp"
    b"VKJY3ozL8/2iQc+S+3wnRgOF6TuGn+YHmTJf3G+EUlpbzf0qO5/l8klplBLno2iL4fJ9sfGQ26nielRryBTFZtaV4UMzNaG2am26kVO9ZS05Kbfy"
    b"yV0nn09L+VKmwWXni25+u2uNG4l6hs2nOv5EfUr1puPWYpPrdLRmUlkctumMNCouHxtrftKn+rNKt1zstXpdYZgvg50735fke6WyXhYn9Uf6PtWK"
    b"CS1pJm3UQqpRA++7ACxTHN7PVn2t0NpwksAnUIStz+x3uchilyoO0/pYp/2H0mg/4Dh2O+jnh+vlpMPo7JLXwZ7Ig8lZmHL38nLa1foxTemNBwl+"
    b"NM/wLfmRnvsjctmvdFO6FIuUab1zoB8Xkqx09Xkzl71fdmvL7F7mu1ONiWXL6fhmG+OE1WiT0/zl7DpeTDyUd6veqhJesExqxbM7/pAuV9RhhhZB"
    b"/TeXD6NpoXhobAr5RHO7FBi900yoje083cyWS2CwdIeytKxr3ALcL5UbaI/bCD/JVhc7PjPW7xeTVaHHF7rxYTMnx7lFgvXnI/w4cxgX+yWlzBQn"
    b"k8J+Vc3neHa1e8hGmAdVWJTD4BinM9nVw2KitHdiNtnc+flRclbnxNxjYVKQmrlOppLpVIr3rWwrly2WVvvVjOKrKSXSX9aqxZTKzaTZYZYqVRrF"
    b"rr/QbHVWVHvS7Y3m89phQRUH4ymXzrXG9/NGQ5q11Gar/DBbZsrRTqu47rQKg46UKdX6u/stoHxZXa2aPL9qdqOrpphbNZtz0LKHUXE7yhen657M"
    b"+seTbKrcUWh+IEwpTlhvQNzw4/GkkmnnHoraLicBGreDKpNvyTl5WmGG1flwXJ7M2s1WtNQFY03qtHej7XJJ5w7DxDodifurpfi+32/cPxaoVPS+"
    b"kdlXK7Wm1NzS/VR/1ipVHx7K7H1/nCpUow+rpLIsRbP5fisrp7KDyEyi5Eyhn1N3Kdm/6m8ik1x1Wm3cN9Qho4cnu+pDbq/MVy2mPiqiQFVzILba"
    b"fbrUvp/VSqXKYZbLZR6zq+1wws1KkeViwBTAZVonlfZkX0sqtVa+1ChPCqN2q5id10eL4n0jnlaKxVExu8o8NNmp1KG2W67aSnV7HbEX84cb0VFz"
    b"3izrOnXICPfx8pYbZ/v+TLg9jj1uw9v6JN9a+Kd0kl3Eu5WEth10VmNlnwTXZK63R4XptBhdl5PTllSQW+XpbNgZNQb5cXHRnuSU5VzVu1I2xYIG"
    b"3m3irUVF7exEYRHv1Aax1rwWBgwO19N9rbuplSVO9te2992wNPXHomN9yEnl5nQ0y8Zohc0utt0t1S4qIyn+sDnkasUHIZyfSzPtzV+1YNFXLTgG"
    b"fVaCvo9TQfgriT8/QaNPWDDpDBVk0virE8koSwWT0QT+AkWGyQThr+zzu3fhH/vK6IMSviUvi7ouamhQnz4VfdupIsPf0kJQtgGftBjJa0FaTHyC"
    b"xMvKRPPxCwFK+ZEubUTfSFnoqiJrId+Pw+9uVEXRn95BoayoQW00FefijbKQ9z4ZDXXLj0biQg/i1zcbXr0KBknR9e07XzC45JeievP1eDy+DQaH"
    b"+kIXd7r5c8uri5uvYzEuxkSNn8MJvByOOZHHraXF7OZrJs5EIwxU0JQxtI0Cm0QF+Dlf66IAvxNRLsbCb1laiDdfC2NhJHLwc4x/irwYF0XcGe47"
    b"No6OeQQKr+KR+PEIfunSAkEVGdNjBImgjGBcURSFcQT/hJdCXIiIFO6IzA8gpzg2jiAhBczN15zAsrEEgoXfEHCGIz4ucLgOwi3uNTZGBaqyhSHj"
    b"Y248JJhSpTmv7m++ZqMszSL8AK4RHFGOY/AEpYW2FEc6zEyWoSNB5McETdoIlksO6tP1fAhDcjApCrUn6xgUBSCwrxNcXEiMSf0pD3RwQ/mY2HLn"
    b"i0Xhr2CEgb+/jiQiEZbjuADl4+A3HUevEvhNLEJHhAiCfC3dBPnlUhaD2l7TxXkgBXOdVfhRC//MwrCB47dP4FGcKKKvXbgIaPxCC2qiKo0x0nXo"
    b"AjqzVcBNAqRbeGVvgD5+ckMDrGE6xDI+Qmpr6dr4tsp+AXSuSdrNQlmIt3ZyBNiub4f8aDZRlfVCMEqHk+t3z4S6v0MfVzEW8W6iiuLi49OR+ihG"
    b"ZBIW9bHjKMsNj9THxaN8lLGob8QD/dmoj4ZVilnUJ46B/iIW9cHKj+MW9YnRMSMOLeoDKhYxHWPqG1HCcCQ6qC/CAv0N7dTHxDmRHdmpLxEdCvzQ"
    b"Rn0CKw4F0aI+GuiPdVIfI0YTHHukvsgwRnP8CfUJ4zEtxj2oL8EOeZ4/ob4oHRdjvCfGFSwBbSiPRJg4PT4y/IiLs7EjymORKM1FLJSDGR4bRS2U"
    b"jyNQMD4yvDCOimML5WNgeO7I8EMR3lsoHwOIgoVykReoYdSB8gSwBhZVFsrjFMvRgh3lQpSPxcY2lI95kR7FLJQDCYhjJ8pBgNEMfUR5IsHxzCnK"
    b"xyMAKeqBcoHhh1gOOVE+jMQS7MgT5UN5LTppfBQZHmlc5MYxzkbj0Wg8Th1pfCyIGKUGjUfE0Th6RDgFEnZkIRyk7Xh8pPEYvLbR+BhEWNxE+HCM"
    b"qNOBcDYWFRIjO8IjUU6IOyRsQhjC/+00HoVhhhbCI0DjohPhkVE0EhePCGej0WEi7kHjoABGXjQuDolQd9F4PM4PKUD4j5+Gyi6oSQdQsTdDRRVE"
    b"NQglz1N9LgeGirB/Ajgm0uKGup1Li+BWEvSp8Ty1vgj1o9vgVhzOJIAGC7g5LOIUdcgvdNDaEq+JwjPuzCbbVB5p9OAE/QsIuxJlMLI10cfrvjj3"
    b"Ix/N/SjwtcjAxMY+KqAD42lLXoWKPo770XXghdboA1XQFrTgUIy620ahLdK0CXH8/G641nVlEZAWy7Ue0NZzhHL8WawbaTEFSa4bwtn49WzUN2uO"
    b"1qoGb5eKhFSB8faJIBFwZJsrEvTG+xtB0vihLApmc0Ec82vZ7PxmrIzWWnAjaRJUModylWKAXWW66ix4UtY6pjqkLDVFlgSf0+Qx3gfBxtNEHVV7"
    b"1jaTJ/ObXkMZ6P52LIs7Av2UDkyZwDQSWAbG0mStihZhuNFi0oLOL4NTIBFsfBlWl20tTHzpyno0xRwBs5/zC2m5lnn04wRhypIfSfr+JsTGn5E9"
    b"6lwqZSOqY1nZBrcqvwTK22+hXHwOoSk84XnQzyFNfVoqmoTH4oeAFhAbt8BKgAB+rSu3hL7p5e7WpG54NHu+mUqCIC5uR0BqYC1CRdzyiqN+dH27"
    b"nUo6WBkAIvpuGoLh+d13pMFHC6kIk19J86Wi6sAazyFp9GSMGLcNiZ4xW2P7QAO2nYk3QC0Ia/cIjUaZwY10KMqZJWhFRzB9THb2wkcgUlIKSNjP"
    b"h2Aze2DCZG8DEso99efQEBZQAG9gYQDOJI6Ao+fndyEN6Et8OkqHzfT2+EOAXzbhQd2aqJmoknCL/gqCPQUlgEwQitoNVJ7zuysqQI/Vax9epMe1"
    b"pkvjfRAQPtduEDWL6i2ImcnCWTQBRNBoAZe8gFyIm5HMz5dXNJB6gA3FN9MAxy531z6jOIqLmc02EKOOxbAYAToUg8oMKoX5EdfEmD+Ad4UkYIBm"
    b"WPTenKpVHoujMaxpIkI8J0kpzG5BQVJFwg3AM+v54oT+vAzEW0Ps0C5uR2tvvgwiYbnWbhiwl2+x2CfGNalJfqAJgjp8csD7Em5t8EcZG67BYmfw"
    b"MIZKAVaen0A3JtCdzIdXr22i510IcTvIlpmB9EjkSHQR2hrlTZNH9OqgOXgaic7JnQCETIJrh6WOzA/TnpcO4g2NQMKerIqFAEJBEIGGZaxJ/45P"
    b"KcbMzyiSjy1KOqB5BJMFf2XBz43vM5LOo+6OQvTJYCGK4cS5Y4RojHsOAfFoQEyBkK7ACKRXmIMEAii4WM9Bdo5udH4IQldFvzWrhR0AtJSOnhnK"
    b"WukIcsxeXQRvlDrXBk3TQ46GgOuniuqG57SmY4WwRXj9HMKDBhBWz1FQ5HWSMLp5+gGEBlrhdNY4xnB9ZBKjX59NE0RtmgCeny3Ind3T1Gso94pz"
    b"eC+DNYbvVL5zNvnOIXBI6ykSSoGQoaLxr6eTzomZayHGDpBhE3tByWAhq8CMT2QjcJBDMHnLSyybEjZZxIAI9jE4ShDFKkpXluclHO5UBPVp6hlk"
    b"OiMbH5NacCjqW/C7yShosY6CKiTuxSForadTOrSLCsrNTDHKxd0RN3eHaAZ4G0WkgtiEQhG6m/USiGkExjVSuspaHYlvEtvIvHD1hA0N95DgL5ry"
    b"hMBNnwqBZ2NgOwGzNgJGzx50CM1kXpt64cky8mIMTGsKfiRCzdv0EUIssUqDsMJInIDZahMbRKMjQggwIRYUfQTrZpdkjZyKVs49cw5mbsLmM8cw"
    b"vqVrMhYJGcFcR8ASujUDaYHHOzcRN9EZxUeTgaGcWhf/NikdSQLuVFlwHoL2pYXlDM30kp54u5b0Euk2ZXSU6C+KM/uUWTtzm+rHW9YCEYEtDSgE"
    b"oyIQ0ra8Dp605qQngyuejZr/zqVCvb0A0A8xVhzWKwpwuk2uSMK5khHXSnIs95poMQ0Hr1Ui+HhBO52uttkI+tCvvkP0E1yqoqaJwp2ursWP1+eU"
    b"BcjNFzWFtZAenQbOv3qbbjpdjZf0k914JoL/7PAYd5467qU2RGKcI6AzKhMoFnz6pxccKqIf3T6VKRWRW8RwIfZHgQiFXRksU5E0sdO+pvOqbipj"
    b"h4K2eTXPIVnS9BGvguFlBKrAfrO7Pb8J5og73RjwOIj0830dYZkhy1Dcqf9qwvVE5qSJ8himpIogFd5gWoDcQqEIEmJ7Iv+AXAlO1oilSAjBCzUW"
    b"GLgG+mVE6YbilN9IsJpIhvDS4vbYJ8EUiqPZCh2MgXDic8g6O3g3N2YgxmoeCAkijCKjUJzHa4PHY0cWjyGh+HKfJND4Ss+k0ilBe3qnLxi2pkjH"
    b"IJkiCcUfjS5MmUbd4hpBwhI3Y2knCsTmwct+I4tj3SU2QU2TGKvRLcuQMlkZgaIyMBMjZao4V3Rz/DhnFsoi2GIWVEZd4BerKo07fadPj6EX0CCj"
    b"2f4WmSvU7SEoLQSgHuacbjWlvovycRjKR/mQw+lgGJd+PePAGrqCTVAeuoFGuuHo1CfIBHxG8M5V34zFHcc1S9xKyD6wZ7DVGhPt+1HuxXu2QDDk"
    b"u6eYxo0EcaSoOKB4A+gUVQQJeWP9NGOgiAysjsGyVXUUpnXtz53UuLnhxzoGgZgBFxdGHM3mOnE2F9OwKkiA1SB0QuSOGJ9B0obA9AHSkP7HfwM6"
    b"LNMdPyHp3r+iUdRKVRDBXQXpCCeIk2vTHkZIwwaxG3pgXG1kTsGz2yBj65fFvWLlJSID+MlBQXHKywXXp2RHR5/eAaWC3SeLwseArZTfgOhADPvx"
    b"ybbOhuf9Thee7CZQ4o1RJRPzyFYECgE+42Wj5zkoA1l81pG08unqDfgiOjC/JAs+3fTxzc4pAABvXTjD9bdrDdE98PxIJ+6TKfTcL4z2aBxMqtgw"
    b"ChlLff0BDehlCnnthS1E5aPP7M3s4umYexBhbckFojAS+ePgZnXngEEndR+3lK499qXteDnVRM8op6ONWGoJikzHuRzjtSwD5WzRtsxYJTF+Xval"
    b"64WQL+lbauJaUIKAqjnam1EWAKZvq6xhGWC9fbyPKF2c23Eya0uCgtzlkSlnSU/qdNJgUSHRPhKRChuKQOGinV3PbQlQIFORwW32HKRvjc2eoLiB"
    b"tsYO/sn6ORBpW3/PDRpT+ASJbkB1yaIbQ30829IkL+E4O4tTHBLTjGHhasiyN6NgNlcdqabbf5/jc7ok3nx3hMOHd7LObslQtzYVb99utPYkzWgB"
    b"yB3HZpy1ZPTJaOc24LyW9jkEWtZU3ja7CD+/GkU2bBgssu3yyb4VexI1fMFxPN1CQ+DZvTNbVBM/O/aJmFDkFBn4tyj48UQ9vC/83iNuaJTbq5o2"
    b"6Dl8nx3jpQjxaXcOViB9/hpbne9CIJZwmN254enea8FcZBWSXWZJ84o922wt9iQCw3Bviddzce5E7BJV+xuH9IalQLbRKLKFkpRsOUoeJiCKPXqE"
    b"6myhNmwsw9hYBp1IHtuIETxe5MXxGMbEy4vxJ4/QgwGBLwQ6FlmFJBGLxmPa87C89gmQob7W3hr7Qb6x93aFI7AWirsDMhzlBTgZ3M7KNuORxh4G"
    b"qUJUwwyEm2lLfTwTXjipP+cXa95VHSUyetU19ObHwOkrHpl9H99i94XmylBCqXdOzBqh8vlS31vqCmkfH/b8Xgv0vhB0S5x3cSy+BMa3BST4nSOL"
    b"5S0BgKOf+3R2G/ff5+6jgPEcCEo37QgX5ggE2Pi2wr7ISSJ/oTnaqvisPYkfiljHbgdIIZwTTDgqijiZOpEc9ohs9IftynKnu6cgBzzFjmN2U8YW"
    b"Q2boU7nLeMiXyMk+KceZJgX2Nh1DLANImoi+5ZN7t9cxEhv34Ot35l6qdkyjOrWSzpjjeFf/+Eqa8xPxJGtqJKkjWQyQFoKiX/uQyHHkPCG30N6R"
    b"NQMsjS2zHimVM66Uk8y4N3CpEQMHibxAiTp2Tnn7Pt4LYvc3HVtH1OxjjQC7AbVPm4N4fXLtk3joQbeqN9sPCbeAyMe8CdxCu3OBX1Rw3haD1Tva"
    b"IxVsDMkQhuTO61bK2tvXPrhi+l58hscJ6eiDsfrTy5F5aTFWMAUdRRJriSS8i23V8Jma1hmcesZcZrIJXg9wv6wFQondti1vcxHjXrRAsvOdWh4r"
    b"ulv3kCi4hyjuyWbK2JkC//ZiiWNTn5n29kaWuEURaCPlA3uPFsIYY8ovpF1wCU/rwQ3LMQJL5JgWRJv7to0tokisZuc3b+2V9C1A/mSPJyH19myU"
    b"Y4lDBJsVRfKFaE57NmD4TlmKi49GN7ZtgZC4W/Lgqwk+t97z2bvGUSkjCEXHKRyFwjtCIjJNTujGhUSXrH62GvoE/Q0cbvQex51HjJ1Co71wFO2n"
    b"hrWdGc8lKA5lfjEzVspiH2QLYfa5fTmXIIJNGpSj/GTlIVjusZHzEH+jwD7J57LvLJsM6EsYVsYp3yEofpgI5tw7OKgV+oOSz+F/DOfDkQCU4IAj"
    b"akBeQXsaD2NL42F+ncyuH643Et67nk74fOdTO6GqITHsWvGNaS2Mrb0PefeLydNrjqfL0rG1B75DGzdzZYwOTr3IMhHOa9JGmrqZB2RP2GGpf3c8"
    b"ycrpcOyAcz/MsjzJtkFb4i9acmd9dWu+Hjuz5IVT5xhnyDx3tc0GVp+uTXar3BY0tiIp17/BVCtz6c6nT6jiGKtmewZTyNNgxwlDHvLqrVlJXikI"
    b"MDpOAPJwi71kkGm7jGRFE4UnvP+NDlfQTtHgmUKMGYzC23a49YeTbDjWFmDDz565TaS1z5F6xGBBTc4wnmwpHffXbo9ZxSwCJTDi5RFKJN5sfUEf"
    b"EnHXSBtZbmucQ/nU9t8owdrpf/4mbOXESxnDZFY3N2ggQVWWdlqyOSK35vugkSEylNfqFZoS+Fu4i7cmHkffuAXkMK2wMrULKMaLflDqsQ0cn5H3"
    b"aURQbaKcwaKcVHSn6576oZy3I4tbS4sFmGZ2xe944/Jx3yivPHxcyrQLOGzGYPiBtMeSOg8aKiEQmkoL3e3oegh+VdxI4haZsk9ue9a0xFg8ikN+"
    b"U29xNm3UHGHcxGwf2SdLT85N4rfQhHvX39GfbSfQOsfjqEJcQmcg9mUDjXbmJDKuMUPIMYEZeEXl8FoY6IziCXrucjsjyDh4YWh0u1fDHMkKv3Pw"
    b"mVsBWymwpmR2cpKnB348hPCS22Ql4BkBO7PknEH3w5LKHZLNnohtwh99S6o3gcgnPZ3ZfXpDnre2tebqkeDl5Uy79ipOZnxmL4MmnrM2UqWlbSON"
    b"ZLwYjMCaCb+OmPxbssuwcnI5zboaMEwGI6hpUCgy+J7f/Y9zEYjsCjGxib0ESiZ7IhndFh3FregAkjBmLvUz8WQs/8UW0iSnioz2QWJQGi6qO/cm"
    b"EfdIvWFip/k8Uc4jnyeG4TCS6Uy3yEoNdRnJ6D3nslAxVSNVZlM2HBrJAzsJhiDHHO71dL03npGyUlo9o93EvkBnmvDi2GqR7ATTJb/22ePdzuiB"
    b"O0htz0pFqtbGPD8oK92WoWWX7i8lMJ09o/J8GlJ4YYfFXRf5RwQfCPDrJ4+9nrdtwj17RjtsmH1dbp7vwLERkLD45eUGTqOCjp1rYYWvHUvBYp1m"
    b"0jAhB8/WOPhrNuUMfmHODXYaRIy/OB2v6B1hXo/kU5dBy3rzY9QQVg5pA3YLgpt6G+s9Ow8IntEeR1vIgIg6TSo+dbwSbuMPL5xTsrK2QA0RrIwp"
    b"kGxakGSSmzFJu1mcMI60kDCVcQDr9Egaa50Fcp+tOjkS6j6+x9gyKZjTowhe570oY3/ZfS4Nl9tP82D6OZ7NsJMGUSPknIy7C+uIgMNmMlEUPa8A"
    b"7FKP9VAICNVxD8VGkXJ7e452tYuRfTRiQ1s7Kq5AmFMonw8NMSHOETsCJjrx6I8BDtcsHdzvOn8S4U6TZyMRD2XLeCjbqGfybIL2UODIB33WhSc7"
    b"ndqw9WwldDgmHcMpj267wbahjlU86yRCCjfzEA8cS8SD3VF9Ic8eiQPfqYRw/XVLqgdNzxbmESTyxsWWNkbC45F2N/TtMcoRjhyZ1V6HsdW5taW+"
    b"IxvfdVaIwbLCEv2ObiKuoXBFg1udTtGZwZlbR949OkrgcmZPnCU8Bj7E7yR1VP41sYprS9EJJ+sJpyGl7BU5j4pf4/hNcrl01Iy6ah4lxg8+cHH8"
    b"FaIjY/Xa1pnPQ8zgBLJbk0ztAoI9iZmp4J86ujubG2YeS3OdSzzGpLGXZ7/nI0pkrevclmvPgKFN1hJh8gGTiQNWwnDgNJ+JrKd3sgihppPjbG4i"
    b"cTT22mGkQqxHvSN2bH4n7ZH5z3ll/kej9qwntxJzJ1sSVSjgHVBTzBra4qXzt7ZlwzFEpwS3+Vkxyi4ET8nCssLNvUGwN25tz0FFRRkFN2bOpvUO"
    b"Ix8fErphvGNWmDQ8xGWES2Bx6db/J3NCbPTvEqEIkREDkSdKwKHg8aK7Emrsa+Lx/hzGmROnztw4w2oC31R3dWSoKFJrJ7alyduUZTeeDzUcLTm7"
    b"ZmDdNiAxXkyjgRg4NvPDjI+5+JslSvR1m5O1+cf2tCevzCQj0pewmW+a6x2Bz9su80IuG/FEbtwjyhC1WcFRD9QR08WcsmvR8Sp5WPxAg88vHyA3"
    b"40hQyec+mG3cpWOfKEaOy2BF2DzVMOTyEFcF+4SIjPFOcCN4fsFrZ452qnOFWJfBFz+GNI8RJrdoszdwLOUS8A2UAKJUWI9EIQgClWRDoZ/XTz8O"
    b"/NhM0UdPtnMpJLLlvELn1p1Yh6SB7YYda1ToDw2GAwggVchu2dM7n9fxCHvdIC+g4Kg70d8I3eXN641uXb8fxJ3+fNq770bSrkwZfdSEASNf1cy2"
    b"DNjyQdE7AYjv+umNQ5xmWTua2ON+9/xiw2uenbycJ37swtX3+WFdZW8a1JU57gbcOVxO5fdncHLm4IU3Qm34swVjUjjkiav8cNx4UcftOSp74WDw"
    b"02lw+IhQew4xGc8GM7lxNQ105FPG+GiOdebKN+J1pNJ9hg8W8Bl4Qod2RKDKvQ+LWHwM56jKX8u08N5sNpvbTC/3DSPuy61YDiW4AOTEekRP3lnm"
    b"z1Yt83Si136y1f4t9xTYMnoYlFf5G0pdP0LhM7jb4yaMF6JTXli03VlGbHBroi7D9AW31uXE06d2MOsVMY9SXk58LHEOCmyL37pc8ohZ22E+GC8Z"
    b"+0vv1cUm7mlAw7SHzyRfvWS0OpDhtX3AUh7I4Dy3JIhx7okMr6m533ssOG2LsmETAlj8a7B+RR505Ui0XU8WSZxJJHi2N/B5W/YxIy/fh4nK0WDK"
    b"HONZ5GQHurwKs/qbrmxxBhktW9W8o8e4rdltzZ/uf0e8Eq+RuKstQLjJEkAsoNOHoGd9PD6SSFbaR85e+xDiQfdii3Kh+MiNvj5eRecWQaKLGhKE"
    b"SGSOFBVwQ+6aPl4kEAyif4IqSfQ6ze6WQFCT48fkSXQZ9cZ5KtwHSrex3zDguDHB0Qovp6MpLKsr09u5r+d5WwE6y3301nXBenZxINoMJqkJ6H4/"
    b"1JGKsxW9D+45GqF9HRR9xSmDxs48c9wfitrOV0ZuHZdBYpvrzeds3Wl6CRewllVplJErCd4wA9aYAWU71v3GseyHTM3zxLfe2TFWexOuN5wztV/1"
    b"eu0EgGSNuaaM3zhsIa8a5KyPoPIT4O3JR2su3vmeHsP67DM5P/bZai4AHPVOoXCcpnRC431q9o076xToBm29RJ6E5iN0pqhXHpdbIDcC2/U2zrXf"
    b"hxGw5XsEiJC9fnIf/MFRDPc9H4RDf3Dnb77a4zfSddDQWXYP9+Qi0d/QUMAvo1ngN9ETkeVP53jxNwMtIVi3K+FOiTvP0g6HExTZjeWXK6ciCMug"
    b"56NiIlwEDIBO65NuUfa95/01x43cc2ri7d16Ud8rtHE+LeJUybKvmbBOwyvusEID5yxMLOhp7pUwprtvR1zDO8Lwqjhye6HPDmn3hlCE3c37/00U"
    b"H8EnptcDmEsLbP8Qy8snaeTjHjjECX4z/iWIGliFtz5lLhELC3m7wBbkwMkIO/lgiOEbMiUd213WveQBI0J37oYA+3lMr1w166Lis2aqeS3UycFI"
    b"o5zs0R2v8nz3ysa/M2PCnufoYb647+glVz2YpOmKKR+DoVaMlISaT64oPL0GMcaZ9yA+Iz9b4ifutMFXs27wpsDEd+ZadPJyiS8MP2Z2Rk/SlO3u"
    b"HNQOOvJrnG6b8YGN0wNv4KCoItLYrSn8dZKuQM4cu/wOjzgCrucLnTpjVvz99JKX0ESVlu4EPNOwZU8N22fcILQNkH/FJ9vZM2IkRywjGXuyuNrC"
    b"qK494QNYuI56vO/heNuQq/uF+aBtSUvKqCCaFcwHkG6qGc93DGl1sSCwmu81q+djD9bdOSdNPSqf25904ccgK3ELUhitxglGjAoLzVXBNpRZZauJ"
    b"zkqabXJmJVGzhnoXWqznwTl44QH8NJZEWdACQGwT0FDqvuk+X20eR3fR2klCrtntkzst+TiKT+aHovxku1bOIArKmbTAeGdq2zoil604d1ZtssoG"
    b"XOSHnbGJOfelz17FaeGrzuvTwNcA2lBUqyh28gKfvzg9ex925GJPFSmilqjrAJbmm4niknjxRrhTVxRkm/iMHZEQ1ln4wiJQS9DGOFGp83vNp4Ic"
    b"xbFSVIJSwH2gB0VxQWIB3mEXNsG8JexiRVGstPX4SaAl4j7j5UhzpKhzd4vYwjPEQx0rsnHl2dsv1LXn/ph/Xr+t9XTj8pwWPsJEtjvMIwmk/Mz9"
    b"mQiJpAIipVPmoOzqNQqoOL2SwYPc7FJdJzH6F+JOnPftDe++XkqjWRYD9+ROD3Nk4DFex5kd7f/fPvxlYh+fNHg1udZxCpaOeRyrfWck5OSBX9Ch"
    b"BseGNPeWc9XOkKQtmmi7XAJ/EMBOJHbWT7xBKr71+oJzdGLfVuVOjqi88yLhM5e7v/sa2xrIeH9yG0D4osKXBOPxQKPZj7GcQVFVlWMQ1/i+BdBf"
    b"AKANkOQErH+8mtk3FaKuRE1vRvTow8w/ROpvyKNvndlVjCHpYp4HBlj89Y2n10PTyKRzSVLbOSnqZJOa2IA2EWiuskml2DBCgtLOwa6dCPzaLnmc"
    b"xuHzu/dhfBbqAzwg6xv+Rd4K/KNtJuiqXU27uzA+wHJBNtbuLqgLH8EyfsT7fiSf/O4C7ftd+HZzeQHtprq+vAmHt9ttaBsJKeokzFAUFYaeLz68"
    b"F8Sx9uE96donCXcXUnC9RO6ueuFD0YqUsoPu0fl1Bv4PDSY+dD/d3SWyRi99ZNft7tJ+B6VZan5W5u4SSx1HMfqwjFn+4T36Ko7PvoF3d8mEaO7S"
    b"J9xdVphYiPbRiVA0SdOhqA//BYIE/mO4EOdLhLgyE0PFDFT1cSF2w4Xi0yD8dRn27JqGN6jnObRJ+OhIMAJj+SI+8s88HmKCUeOH8WoeZELxIMAB"
    b"/0Z9UAH1HJ7AH4I4FwInQFsu7DEs/P/CAAeNnQihAWH4IEjAaSTEyjCjEBti0WWd8CeK3oUiQfwDYyAU8zGhRDAUh0cuiF5voJqMHnxGoVkHtwiS"
    b"5kHcV5B0HMSDTINovCAeGl7gilAriFtG8I9YEHcQgwknYOrQOXq5QdVkXC9ISn1GnXIUMB+XcXMf6euAkEQumvGNdoB25tI32pN/1btLAAFj0ROD"
    b"OJfyNRRGYXj0h4ZJ0XMqSAPE6PF8tyhNbjQ9068N1CiBlMOAMgTQ09d04sx7OhbiSJWYvYYJeCXqiwGVJkLMHBAFhD5Ci42yu8nSkQfu/DQIg76C"
    b"ngrNANd0uDkQM/xH/j7fp3Et2Bs6jWwA20E2yPrwf0G2AqTFbdgQM6J8QHhRg4LxnykN6zyCOVGEmqOECkORDv3CBMmdY6+tP6x8NMSAAEgE4U+Z"
    b"jsMjkDU84zKA6lChWfgVDUVkRJPwh8f4xfAgGQIr46NkADrmekGhV0aX5+FUZq/Tkovs46GonRZA2sA0GAwIA48ssNMLiMG3qL3KFyDTzAWfB6Fz"
    b"7vXlR17dmX7RfRI+mAgSqD40EerSZ0pSRNmmEsIv1B0id8ZB7nFM0p0YH8EyL2KgOIrk+CbyghBAG+mvTZZFog94CDDHoD9l0BQM9B1/AYloj/Y1"
    b"QgfqYaY04p4j/7wCKgo7vwZuBIBDdBbHf5B+4SogtEBgTBOwVgC3L14GiogByeK38wjQBT1NnB+bmBWvzSeCcMKbA5MVoLEMT0xB68iwaDAQM40l"
    b"sZLFOhZzCAX6Lr6JhyI8VCCFQXjKc/bfQWbwAoCS/KqwAsrniTrhLOCQPuOmMVhRX3xDM873hvLhpiDzk86WHAA9cFAgjZAYB7uAnYLJUME8F5nG"
    b"5sGYLzJ9gb8FZbt4ndsSPoNCzncExqquqK8wGKwzZrAI0h4mhyUQ11kcFjM5LOaYH4PIBhaPjofYCrIs0FmUPIiaFSh8Cin9TSixogycsj6CLxYL"
    b"ZfzLeI3+m4Zic0BUEMgFHlc0WQyrvdkC90MFne3RSNMgAc4mArlQxFCoIaIyQxxMhJiRXoajYVw6O4n92p1YSxImxi6yfMGyFqSNZVmjkP4FlPEo"
    b"iR0NSMpJZP4CLyK4DIaRjSNr4FIP97i0ys9RW5/vPUkJMRuDg4+L4QVKATeLzaQcL4v9g93cl0YXPrzdgvz3u4sxL2uoxloDn0UVx3cXX1t0FTYm"
    b"BX/DSNAL9qPMjozkdmsaBODP/+Xz33z+l8+//Py3n3/x+Xt4+tnn731ffvvzz7/8BB5/9eV30CtftYc8E9Sbx1SM1OwLH97uMX59+K3f6mSarUKt"
    b"+lu/ZcFja0TO/RhtyA9okmw/5GtNq8XpWMgnvLAmSGLsPn2/BMyQHxdmTexUGJO1zvnYl+7u4vNffv7pl9/+8jsw1V9+/qfPP//8swsf/vKS1yvf"
    b"v/6j7/Nfff7p51/Br5+eoghqfPl9wOL3X37HB7V+Dj8AnfDyp+YS89pSWa6XdxfEITWKzY/Q4zUxvNETCnCtN/YsjqtNZu6BLeNgyKs0Zp0bcQ9k"
    b"+oAuyiIjvYp9H7bfh/qCLIN5Msq1CP8ZY+snX/4QsP1HxwVwFr+CEOIoeGGEONKiip/nvGThBuX6m4xpkwG6sjRKSfkH+0vjNlQfSct/DSjDzbCg"
    b"wiuDEEGaE/7LSXp+PfTiEPyRs4sPYce7Y/MyQt/Fh2oP0XWwdd8s1B9aZt0wgtyYhXN+5qYeADulP3z+CyBzIFHg/V9+/rsTogbk0R9cYmuNbudH"
    b"57iMRUUFFx/+7Sd/7jW284cNDOt4woUPiB/WG4Uk3ZTxfwEkv/jyR4gLv/yhD7HdEVZgK9sEDVJ0dE7gI89tw1XC0oYU3V2Y/pMjVdoQsE6qfmWh"
    b"jY4cC/0BZMUvEcif/xGB/eWPfPDTJWm//InXuhOMYuAXBtwO9Nq5/U2Tr4pb18wtL+/fPXWzp9fmjuf95Q9duuXLH76GAAT7C7O30Zf90UZo5KjR"
    b"kaU1cvzZem3kiLgoz8EWF96cZMtaIcDigpZRAD/w7u3dRZC2dQBd4GrO4f7ajhKkSbAe+Qmg6megk+ytof1IkTGzfEBPFs4MN8lViIWpuxBnIbsL"
    b"SRryaSlOWXEX4zxPpIYtWJwg6jh4+V5X4c/UUjLKjrit2khBBAZtL1wST0X2CCD+n5EWRQRkLbs+PRnC3o/P/BjMBTZxzlgGuBL6cI1ZzY54i7Sc"
    b"9oZx8PTigy/se7VX7OJ8ALn1U7AZfnHs8QfPwvrSzRumYquLrBZkpPyFbeg3j2md6XjDmLa6n//88y+xpfS7YBkBm/+AoQ0cm1lVNlgMuvstIv1e"
    b"BcdR3c1avwRG+h0Qtj/BoteQR7/6/Evf57/HXP69D0umX335XSSaEAL/3jmjz//k4keYMhYProY/fOZmvrRt5oS1yBwMXCO3BO0ivAERBmPiWf82"
    b"0uFf/oSY9E7Y4C8VP+E9Bieg+PQTEmfovCLicZ1sQdjqhLEIcxTZjSS0oUMkovFIDE9vTWJVKyDz86hYlJlNpxA/xqqKNrywE0A8EpcCNM4QEgjQ"
    b"XkxF0jSEPhfaDKg+/xms4d8AdViUgU38L7/7bz/570esOYcwu8BoEnU0mHfff4XVHloHkDJG/wYhAj2hUWwL47TZzptwxwQ7m95p4p/ElrJ2ll1q"
    b"yMkZf4UBQSb27xJhi1TzrwDM3/Z0cE7cFYe6w+/IGXCc+oC9QnwS3Hi34eW1OJcWx00qUsLvXCULZUv2tEyisSuIY/6gbeoP5LeXj+NpkhomgFXA"
    b"a5Jg+frW8VcygO2nA3n/xYmf7z2MUWId4/SQwrEXy8ZxnKR1048L1SR7OAV8aLwyrzE6xgNetNKwXjr1QwwgiCPiZYk5vW3HED58u7Z7IBwp83ZM"
    b"LSpGI9snZGoBK0P6wr1geIFcVt77MHLm8BO6kfAYb0HnCi4cXpvzzpu3BFzc3qUV1j1OzdPYNJIYLT7EZypNypE2ULRUZMmS77yuzKXREYajmDM7"
    b"+mBwqSEukMpxeUFYSpmC0FrZoSryM7wYHjzwawZUHHKVXy5leDTTSiy7H3PEPxvuDZZ3f2uKVyhCyvR7T3Jyo5wE570derLeaI/ciNN9ePfOmN57"
    b"EloxqBvnUXhE64w3Rp6Jk1isy1tdtunxrlZT4UqTxQlyT3vCaQcXXlGEC6Ie/h5WkyzvP4Dh8b2prnHoYcrYZ2LB+yY0fwvOO/Ph/dLeQ8ukT0sK"
    b"OS5wRXSATXlo5aph7i7YOiMpDq+KHlLLS/jgXlAehI1IyfBry9c4npUwtS36jRqs5Q9HMFEKkgO4PGbvoxaBjl9YJERRF+eUvIexBWQ/B6PCclYA"
    b"4z89ZytYbOPsx5C/c0n3XM9fiztMJgiTWTnZwRZd9IxfGy9/g0zxqphxRmrP4/mFeCGKLLhjuL9erPANPGywoweyTsPFmPuIuJ1GSDAGc4KNie2x"
    b"5F9++T2DeY3IkFcsLnKqcY4JSae7Bl567kXeVNb6cq3bgMXMeUotrpm8D5OGL1nJx5wod3zJaX87jG6bylo6J4z5/cPn/wYy83sf8r+wSrQH1/7F"
    b"I9jkM7wiqIlsXnj+E0w/PhxwQG++Dxki6LhsjpxEGPO/e8b4vVfnmIHoskiMe4wJbo6/zoRCTSZ1QmLoCEe8/3jq2b7zgQ28t9jHJwLEIUHI4QgP"
    b"wMiL37g6fZURXeN+/q+wGv8IXjuOGSN6sqtA29EOoufeG5+WsQ2BgDd0oamcf2KGbTF9AFub798vVdHWsemTQineYcRdn5/JixqH6Iblvmkg3MUw"
    b"fwEg/cod0PhbgO9PX9VBDqnq6tYhV11M6K1SSPp82r6bZScL8vrBCEH+f0UUjlFRpMYSBojrMacjWfP7KJRj0sc5c8geHwQxc1bahHyEWkCa/+LL"
    b"H3/5A6TEsfSByv+LIVr+Fp7/GH797PM/+aDP70nxl5/40CYHCvkiRfYHxADAwOLQAbQ5gfvLHxMpZUeFeRQE8ICX4MN7fF7DWGOUIK5c+LB/Dfbn"
    b"TkJHFGDJEKpNjFVQa59xG80H3+e/fgPs78PGYK+OuUB7ECfDwTB/aWwMnOnYtuiE16wjMy9yD7KvNbFp1H5Z5fgyu5EoOxSPZaTaj5xcvECJx3My"
    b"1gJgo+77L/8RkPbzL79toMYg0DpoYGl34ZvzO1lcTFDcj46i/h3oRNals10L3Xl5QY7ioNXGheiCGGdX1GlXf/75l86uMnhz/Ad0ZE76ZaH5Z1hQ"
    b"nqpjlFUAf/0jySSwROiHz/8bqGhM/j8zApY/wdYPCtAiPgB5hCKYPw348G/k9P7DkUMcNteX3wU2/OujJfXlTw3O/yeywkjLo9b/gkK/v3KzK5Kh"
    b"aMfq52/jWhjqz6Hxn6DI8JkZo5doxnhmv4fHA2i+/J7vPlkJGmHA7wFsI30ATe/nZC5GUJoMiCD9RzxljBuUZvATkAc/x0MhDYXBhDn96//9+S9d"
    b"guJPzHDj32GU/DP8R0Awopy//Pzzf/0F2W9CgWz4/QtLAH35n6HK3+Hh8EYe8k1/AbYSDPOGRUbd/j1CNOr477Fk+5m1C4gAQI8EVCgKGf6ZoTXf"
    b"GSr7eDzLFVGx+XO/hmoV0BVyVdz3iWT4L3Yis6vBF2LMmqif6e2vTqnsJcVKZBw6SaidMdcID5LvNXwIh/GpM/wlEElHl+L6SIBUM05Py3t0Lk0C"
    b"ZiWRRJ+ykPe+uYQOWWj42O9oyi8moma0e1CWoXfj9YLskKIAc05U5ii+fYW87jxOPwsYJ5mNXyS7wviBb1ggz+heC6gJoOHCuwpI0BC5h9NeK4AC"
    b"wLZ3js6Dx1Gvb83ulvxEtLc41gnaYbnG57yPFWlX1466VufiAoez7qDFB/qbb9BYH6hvvsEQf4hb1dCRjTuj7rdkCGlxhWsF6YA1pvWGiZNC7OmS"
    b"ej8ORbnr69NiNGQYgX59fX1DwYiqqK/VhQ+dfw6glwE0OMIhrO+NCQMZGp8koQJG4fPtu+fjavK6zo+mD8eYPV7SAFrkADm4v5UWx0VbKMry7ur6"
    b"7sMTdOOTxldfwetPn75CjeAf1Az+wQ3hX3gXqpMT2xl05YxR1MTnX2tDTVQ3ovrpE+IOZYwJKwRMY7S455cwQ/Gru7tLE9rLa2PWCAwL62if/g4B"
    b"ECL3X2RkcQ7/BPAmAHmxWovqvmVet3KJ31xeYyK9wz9gLdE/Iew1GDND/QLEqJL3uOgE1N3VJgBLiegVsGItMSqylhkt0eYaUZMs6r7JnYODqAD+"
    b"7zqA7kO4W6xlwDs4xaJ+RwUQr98B5aAPCNXwBTLwC7qxVk/bL0ZXaHV8GOJJyFjjT58wMomYMIC/RbUMyElC5B05w4UxZHE6ADNBU7gOkCtr7myk"
    b"aLT78SRE6CyMa/6YpqjrMPwVIEbdaYPrWwNC0iUs6XFG10+YWkL4gFPI+irn3SV+RFdb9a8u/aSh/3K5u768taGDlD8b3ePxoXeEt+snk56Suq5K"
    b"IF3Fq0vHdtJloAUvFhPSDNbnxQbo6OZl4HRuNhz4L30/ury+xauG2wBcz/bV0pXllXhcLrTinz5dAfGJIeNig4LwFaYBV9EdqhqShOvTtQTVYLy8"
    b"tSiIzASlbmxE22Qc125cWotCSIXXnHz3zTfe5VcYCtI/3l0/fX3rnPYcaqE3ZOIE6imhkpEoyVeIwUITUU8htAJk9zLaLmwCr15dh6aG1AbU3U39"
    b"0YCqKHPC0yNczRDb8DpIM3hGZBUJNUEj+IPI5hK/c/HeST8BGy+YigwPaSHryGNkOj6yqgbxGHoZqWVSAFKlgPdZgW+dXGzw9i3p5EXSA/q6DFxS"
    b"l69QKCbp16sRQr6kMK3ayOnZQp4xC7yF6JoGdWvnViPxfBJC8pxg+fWJGExn4yQib66vLZwQseYiIw18UGEtIzpC60CE5LUhK5FaUUUQ85qeXIAN"
    b"hlpk0R0xV1hZmRL11qLF52tH30jrkEs2rhbo65poCNtKO0WkITdRRUtaGjA/23tFrPagXBEC6xOwCc9/ZUpQk58JV+zvjLpBjMZzPAEEd2uH+Gof"
    b"JEvwYywJxiq5EeT6xxi0sDXWs6m5lKF2B56371QZX5lYxrYPKEDXWp7e0wSkhEUJRhEvCFjRl8H2FBfQ3aVZCaEn8LQEKxkM0BvEIM/XtwBHSCEj"
    b"Y150lmCN7CzCuvgWgX06ErlVA0YyZnAy2jtC3actDUGL9kUvAyKQi8HronFZC8hf6tMnMSRpdWLf390R5vj0CSHcXEOLtm6dcuJEZO/vxNBbF9rU"
    b"wi+qapdCtg1l0sLd/oOhK7/5Zv/eePQTqvmW9A1URIqvw6Qcuqevb0Ic7g7UkYqvDUyLY34t66bEw0cQrp6Ml8SEPCLcB1b+/snbsLuyabjr5xGK"
    b"dV/9FmhtjC0sjLA+e5KEG1vNgDmjZy9R49RwmDINJrQwjsXK68SAVCchBlhM1IdDI98dNfJJ/2/ofL0EMoXFNXB4tt4IbSbJr9SVFU236mPMmg28"
    b"+QR9IPUygMQi0VwvgDsT9ydMYTcyYdK6KpfEPXrkZd14AuXKw6NTtvH6nYt6YZTlHUvZqBVJ1LunJNrFbC9vePQFUHEZwL/TAAeU+HFJHfwdUmES"
    b"wr4PKjBrGEV50PHg9GQWwg1misCl7xK9hpXSptIYwfptkL6hEfOgBs/fiSGY70dT0RtOCQYJXBASc7i8fvJghBPt8fwyiW2nIlpVg7jOIPQrMSSI"
    b"ss73nWjESDNeoVgpwEZ/S0dvnEXMt2RSN7Qbu15yxG8O9WOMXUulAXCoDYg/Z/23I+Eog7G8xEg5iknDqTIKkFv67hJtRGrAzyMdLLZ3BPBK5iF5"
    b"92QcILoRQOIg/y5kPhj+HrqFD8xRHX2to0Pqgo9KengoPJQzd5dvPdR0abYj547u3jJkEp9VMhu2CrnqHR4VnIJ/+8mf+y79aBbm5yqsQjKA2apU"
    b"qKbvnsixgZvvPMEFoUbeXwaojwFyEhpV/TOcr/cHeAfzj6ESeXMZoD8GjERgVMsWVbfNGqobdS4DzMeAeb891P9PKA755XdRWtGXP0KgQFVldhmI"
    b"fAzgs8akT5JbbITxUCwUauHXlwH2YwBfCSUaVb93J9FCVfT+MsB9tFbrvlauNVt3TwtRQa3+Dxj+b3FI8e9N8KHV1/FYjErELj8GJujSJFTxP6NQ"
    b"JArvmlU4Pj6KMVBFUVE8C6PU2E7/B6hrdTWKxVlWvESwrnGtvwbEIHTjtzEqjuZyhA/nx6miim2owkKXQ/fAGDwOLajry8CTdT076MGAJuKvTGwk"
    b"fX9zOQRyuURsYMSVtNHd5u6D6YfeYe/t28vLm801mLP4Avyr8HffvP9wcfkxPAmM7j5cPV1+c3lz+Q1w8S0A9x49yzp6/IAeJ/jxAj2u1gr6cXF5"
    b"AT++jiRuL5+/G328tsaWRsrd1SIwkrW7S2l0Cfrg0p4pcOmHN/5Lz5tDXjt3eOkHCrfyByxuAqTpGpovTBTP9NMn9ASGj4ju6RG+RWU3JjJsGPgP"
    b"320+/+3HsIQUekhbypJ+dRmCxzm/vCIhVpiVZXYbPHYPco4PDNEnLtDguzs8/BV/Hdgbj0Niqe1A2JrKyrf7lr7BioFC31K4QgEbCfwG6b0V2tmF"
    b"yD5IYG88QC9+vzmMcHe1+076+OkTdR282htPaBgrhoQ7QjuYUPRslFHPBopm0kK4U+8+qCH0ZCIOXA5cpixFFbs25gsgQCBD/A7v3mnffPPVV2rI"
    b"Sv0nP62s/G++seHGVh6wNbn+QJm94wMhqPevzO6/xTzsudd5eWPr5NOny89/inbdHRnyFiHgraManhRYIOo1UrCmBIIh/pujdxweB4K2SUNSZF9y"
    b"XpYE9CEKIJundzb1vUHhQw1T1CUsc/g//E/CE/schL8Z4+//IRzSwWuEhuYCXV5aIb79nX8T0mQJiJAKsNeB+fE3F4hdB4Tj7/h1QBb55d3V/kcs"
    b"zIcCO/tHNEUh3+H60ycopChUfIzcgkVOf/PNnPz9/o5mvvlGwD+E93ffRWjc27dM4oaJB+BXhLL97fj58bt5kP747eYGwW2L7CIlgbIPriRNMalz"
    b"c3fEFCo2VfDm2+M0/MBajlk6ChAabi5BeV26hroXZfltQ12+16W5iBuhByRqNkjQmCc8vU9RvH784tJvTXkDQL8Po96RVHQkE5BPY7w+2r9gOjdP"
    b"q6FNRVeq9w9oaDupZkebtABBZno8vif8IajvQP+SuwRrJWI0BUZTBXTIDVI2LREaBMhxvZtLrLDRAY+bS3zA4zIgSOoNHcDiGcghQNJ8bi5BkV7i"
    b"IPINkrDPNhCMq3qvNHPZeFW909AHLjTjizFXwKTmM+JTNOinTybbmm+s5YX2IQTSFZa9YOEiCSoA3WtbCXl4Gn4Lo4Ei9Blg3wh3yPL5Dok8kM8f"
    b"v2M+Bo8FQ1xwi1OXb0kzS86gpnZxf5RAgaFNpH36RLQEVCBy7DpoFAzNAkf/lmA86f8oMofHZ7Mxipig5vZjR5c3SMV8xYfshSAUvvpq6CgyhY+z"
    b"IvZQboU7Z+kHZ1PQWM7374cnnVAWiAKx2GFiphkTMh6u+O/I6oAdZD5ZGkr4sRYC6vr0CXAcBNyi+JlFRfhkpnalBbSpsr070pRJVGgr0ouqCGWj"
    b"GDNoI/Clv/kG09X1rSlCTJpH/WJtj1UdikCb9Pa0uEG9mzp5vSQ/j6NYCsYwm6/NquCXna1rKiOrMrF/3PW/2hxhP/Yry+Cbnsz2PByynARQzjdw"
    b"A/PsxnwZjKerkSVITjTlDTgao9B6CV4HuqzAQ72SGoAR/9XICP9+Syr/tZn79fmXpJKBCbDEbGCAiQseXBbHgrQAXm47FSAWwKjTwCk315BID9Tk"
    b"+tp4uEOVvqM+fguvwYS4NBcZFdtGA48rS9CkBcbXT5Z0somp8bdYUN2Mbx2ggZsaQnIQW5/OHltIaGmBGeoPCP2OMAB0Nfs2iEturmZoNRzMTSII"
    b"t0bdmWsw2wC6MpkgZAQkIbDlF7rJGTZhC6LuiBm0i4KwBgz3FeEJAxUkKG+YhYs71JfhNXzl4Cfo4Oarr9Br1I+yuLbewirjTRpRRq62WSrAtHSy"
    b"e2NDkbkAOKBnQxdOtwCojFnM7rCkPmoBp8o1z7vg6By2cEHlz0Dlg8oGL+SKyPqP39Efr/3gEVm/qY9YjZ/oTXTpPqIza3xyVemdk6oChNGEO2wk"
    b"I+Asq/bOZqp+i0a0278n9gL6iB4C9cpmBXsYt8QqskF8RIaukrlLeObGgAJUhV9XBHhgNzPbkLjf5mEvY6vW8LyO5/Yo5OQ5z/GhwT+81wWrJ5S0"
    b"h5Dlyqe0PjV34UzNw+VDZec0dAjAV5gKvzUsd3i8uSTpcij9CBs9DvsMOQQADRIZagjl9xmTPZX5aOIkufASCRW/MdAlmp15jIhMzD4FBKVBPZe4"
    b"uQ3xx2PV6Ky54GxofLrLsv/M5TBh/OAq8Dy0YHxh8aQT9MLRiVHg1Ynjo8GohcVUtomQGdgu1MGr6RwWe2lIQpCB4Se2fT1bwgoYXAFod1mzduP6"
    b"p2Yw56cklc2g8i9/ghaUTO1o/fhxvAGvkddLNyzmZzNMgx07DqrTGDptZR2JdmMKVUPHlh3+CEkYu1ID4DEvQARgqUn0kGq5eccE36HML2ZB0gql"
    b"gfq+/K84FvjP9qOvOLMQZfi7A4Y4S+3y1i0KzXgtgvUBB7aNwN6l+2i8xxUgKIZmBPcuP/+fOOHvb6D698bpBDPYZ3hBJh9eWrE+5xjQpQ9lMDrd"
    b"9p+jQcxgn9vrJnD8lGDipw4auDRif+eaIFjwj+/PUdGlFRT0jgk+g/Q3bUBevjMpHDSnurjDtMJrygJZCNdIKqMUN8N0BLL+/J+gF5SV+E8kUdSH"
    b"3bDjIarfNtNIUYLp9+StaePg1Eh0RQnMI4SJ+ijE7QmF1ieJz53gc58Ddh2uRB8W1J1iwh7XWqJ9mZCutJdLtF2miVfXdqlgnAE8FVU4a90qFkSS"
    b"EIi2gtFbr9RI8/PJznlsFiRlHN9Kb789ghS8H2JleFShWFgf708SLmzCABYQjz40RjeENj6qhoW2e1zQaepE1I/D/5n7cOv3R0DOSJyhLY3SOWFp"
    b"MVYw8blO3vxAE+XI1ng8MrErRJ/f2uTKAl+dQkBE70K6Ks2NtVx+MISmO3UaUTtaMySsifgCokYPppC1sqoNVJKjT+jV5/+KUp+NhN1f4hi3scfx"
    b"H8nVI4gbjVZkY+/SPLFt6E8zA1uQ7coOYQXhS3dZQTAcFjx/QPKgjUFQrO6v8EGqPzoVOT8jA0FX7wUBXR8jiNYakoXH73E5VBPwqJ//dyMJHJ+D"
    b"+PzzM+3JBVju9mFBPjl5Y1cW5OhohVdn6yU20DXLk4Jn7HWC3fbhrJ1+bfpsKUUBFba4Nh3Vy/eydMKjhHANzW0ZU8QzsyPXlHlop+j3/8xH1t5N"
    b"5mZnlkj81hjAYkYgOnwGygSDVLM3vrEJUbM5OfTzz6Y8f4uwdPYH3aO5X4fQRd5XTl9xjlzWq/+ntWPZjdw43v0VI2OhJrEUFa19SIaihPV6jWzi"
    b"9Rq7i8TBYA7zkjSJ5gHOaAVhNKdcAuSWew5BzgGMOG8g/ob4j1Kv7q5uch5a+yBoSDab3dXV9a5qH1K6KNkOlj1C14BztQEmiJftk7sXw+RdinFY"
    b"y42uuIzKkZSPEoPLZNKsN5/jFfyDC8ngwRvyk1tIvqY0lCvj436r0UU1WlxhEY2yHin7SCJJ+RJ6tDewvbqkQhRw7cfONphfUMgLR4XOuZZL2elm"
    b"jHxvZxwMKsUYsJobizHZHGTnUWmuZ5TfZrLRfDa4Kn9EBr7XowV0XBqTcfrZp7BzWZNzUatXvekURD4uXgnieAU6eX476lPc73wGml8ymAyzyawa"
    b"lat1Wp7JGzk+ezlaLHqXo+Rnb159kbNdfXxxl6zwjTzP8aW1i3TFUnrQgPM7cUxMqZ5jnDleYvInzpl1WjtAlgwoyJhmekBKd294Z+7v5Q00Y1lY"
    b"siyM/lZ9Nwj4fQprZTqqomQXMBN48HNYzwRAcQaTw6i4ZxwJXrJTNt2nP+GfOzrUrt+9ukX30I4+ccapjgUGvH9+jQq8pV5Pq6p3l1/A+ia0OYiA"
    b"pUzBpEPrv7a0LIyJw2GNhq9nt95I3UwFrR1Hv47pFolV0AelNRGmBe+16zuYntXvSl7zJL2/PxjkU2winAga6UknK8F6YjE7K2CYjL7E7f8ccaKv"
    b"KcGlQfKmF+nEiaav/NeSQZZnf8dEEpCZN3Db1OXPbyiJh7J5/qOl0b+bddohHO+iw+wPqlSDGNsIFK5oRwQMpgNud5wn0P5cGwTbniLc3+sHadu9"
    b"K8NGt5skevpMI6btVBCLUprcyDFl+utwliIv18ZLu9PbFLU9sUVJcFLIEbWtyMAYhFIS+06U2Uxjp7WHXQ+RkvsiMjCAKPI/t9KVsS/d9hZEW+Hl"
    b"c3SwglrB9CjuifJJf/r25eelVy/lZUJqVTUnWqgK5l1TCIjfs1zQrj82qkdXJUjvmIMKW4zVI2L5GGSUi7HR2GpARjMRcgmnG7pvCNz1nYhjvtYX"
    b"bnvJOZLxcJrQ9JJOaET7FGIZQKI1u3AWx1aCkuWiBTu0mr3Dw7RnVUtUClqhNLccATlTWWO2nKnTnN9xZSwPwlKrzG2u7GmSbBIUX5rPuqAjJYGN"
    b"UvigtRloAjvvjadLwDc0ri4o+lt3Cfcw1gqDBgRHZ7c4X0V6K+S3tVUSDdyg5MlmMWjmCXMax0ELjJNlhW9kGKhIBmdr5PhAZQYsK9UTDi+cA94Z"
    b"XyRCvg+IBaggfYzxKpmtWApvo+PwUUpRn/U0A223hHWgRioOnkI7rcEfRrWsmtDOQcWg4RO6WVY6Ct3SAxzPmmfhAJFC0+1hqSGfgpZIRZZ05rJF"
    b"mBrkFNgt9nS4bXfTEr3GLYAvIA/OMPQnY2DVlqpXYpNcKpDBaGieWb8k4IQ3YeEc/mKfqUU7jlVxWUfofy3Gpz7VjW9gqEqQPeIRtDPuRpOm9BAa"
    b"corYqZwE5D3Ae9adYBcixE4EeQydagRb7DbBU1mXGE3PUi0epUcAU8ABqvEp7EZeZrerFmXoZsm8dJHRPsPWPCtPs0lsEcXM+w+8giJbwY0i9TtF"
    b"7XJqhlNfCZoIHhdNxIWbnFssaXe6SClbRHlvcGsETCL2sZ8LuRWJS0KN2uoCVEPKqjWPgzZI2qVAcPSJQU6+SWrwxei26enTIa37TgGVx9ogojZs"
    b"Zakj7BiIkjvdlF0cAe2lbd9fXnWkKGbD15tpETrnzM6OO65eZtzxyrnb1NDFO8iuP9gODZQdn+C8UehvbIAWOnx8eEgexlOOFIPm1Bq45GLJzKwJ"
    b"rDSrjF48+9G5ceVAQQzDfuWCvsxSWH3wkTPTvGfoDcoyVKuoVlDVtBPTXGqVHAmBRsOB87g9qJgnTFqCDkHGCLGbSmv6505LJJmdJCdXDjTCcfSR"
    b"2ugamG5Y5ZxLrjf7stp6e6pQtT+6zPV64X/yFoRviu+fw+iwWFAAWM6Ar2sk/0aLWjhWXhzoXuiWk+etVSDdAgUW9b+hegH/3Kg7FbpbBu22TpVu"
    b"j8oMhwliij/2CUONSpz60gr+u8aT+eloNFyI4SAaBAqd6mOCM6qgq8Ic1U2EW/XNqI8aNJl6M0BLLEdb248Y+Bq8cm5cGS3TjsZPzyjmuW2ooK1j"
    b"PpYjprGsq1LPlOjDGnahbFQ2Z+49yHe/POs3pCoMrscYnE1JdDBCq6fbnITA5FTouIx+RONxnMT2SSJgG9GDifH7DdIHd/QDAhgMKVPjUmEtLH+w"
    b"NKJTds/fI2GXMXu1wGItIBytqQ0xJZe3ywk/UQYjKSaw3KyfWJkde9mQncvP9k3Pxa+TnEOTDL9yoPPbvAwG68R614bENc7WJf1sY24bn5+Z8b8S"
    b"u5Rb8mm+OKX83Se1IagKDtjgxCfbE+DvpN+jk1TJjldjZT8esd34M5C7CUQJDQFP63xMv+iEpeMn2V16rnhx1ZFAjq5RHS+rEvoGvLg7E3F6+6zP"
    b"lcztfwqHOzrpUpimpQrLCgtNWJTCHYfXYa0DoC7UD4v2riGoDyzFR/qIpIkC+OkXaSb0S2R9pVXJbUIlncoICv/P8fBr4AAsadAx2Kz0316Beo+X"
    b"kxmmBQB1WoKev6RboyE0QLVYKpTkDoj4xGsvTz7OBAUwtzs9/jjN+qMLtEmHuUh+EWCKIHyrCiCMCXJQ62PsPj3S5UYw8QluHnE7pwxjN2mUIOW7"
    b"PTr5scc1+E3Nj5+k9vXwRVg1HnXK+6o5RdnuQNmZANqnoHvPLuEhNhuwjipFWVrDG5SiWzbLsQU0AxBwfHk5qlptankksXew7q1fjvroZniSK3K7"
    b"O9HPbn3gtR3zBtPlQBF/xtVi4NfTa7x+CYzIdEHHGlzfgMSZUP5cmgpCNxYfEApJe2ftlEN+Y7+8XLfhRuIu3LI5FS/gTF0sTVJRap1L5cWcO5/l"
    b"qxCcB9WQXmrnIHnPrdhexJnD0uotBlYB61/ObgZXBj8mo55wbUc04c1vUDvxX25IrnMTn8D1uAzyLiXbkuwLJT0/V9poW5w/tKQ+9THdZOawacNI"
    b"k8nyww0BgEA3xHpBHwHU8N0dHuLXyXoV9MiqeLUj+dfxwDjXlxhZu8GAwsHs8OCu7RJvsxlsgvHU31grs81GU4xLB96BhD4fOJAEmpm+X0ts6fLI"
    b"F4fAjlZeqCh8rrPt8RJzdoi+9PoLn1TMNIonmJ5+pD5gsY9KTjAl89nldgQsQexNgvYAB2Ywvw8wZLj39zvmeFZ+5HmZm9828ag294BzefiwqGM5"
    b"nFqM/SZuU7LlxW1vNCVmq9fEAbspQXuPD4jc69chlnwfTi+BPoYLtplgregpayNnJ2mdaq3FViakh1sqLAlpY6oNsbsWg1nh92cKlh3sJsrB6Fw0"
    b"d0DsMv91DmhNI/1IFDaZWxQbrkzQm833YX8iH/rQ8hRN35EvRKZix1TGUeI8OTuwzSAf9q834htz18taSQBhTfjTcgrFAt0a5S4g2fxgqNvARBuW"
    b"cE90ozfH7y2EHFg4oeBOwrtf1QPvPX/IBogFth9CLNIlHOqLGJIFFvZw97ZIqpGL5yzdoTLMw0DFhJG6aUWYMFSj+ai3TMMV8V9b+x3R5A4hh4BX"
    b"orQJyRWToNIQY9ASbWmJ8dGJLhARaF+6EERYB+JA1YHYT1wDsXhJroeOUjyc+kAFhIJvp2l3s6yGnTU7pVi6wedZJLThPZav8GXWS15MlzPUCZIV"
    b"BUJiemAPdTSMHsaa5P7G2uFhs7t4uylGRy4dqAtnwQrJIPreuWZ0MsxEobFxJ29npdwphjkmg72cDXvXSRBwAixheD16hmifpCsfT1WQZY17AaHV"
    b"/nSu9NTd2eY0dIysN5/bunoAFH2MJBmqNvcQhHXBwDsSiabi0DIybs/JXdF1Vq8hwHLYCGuYqsnUvEEK2mhLk+reDzOnDZmMJOiWGW6XQKwjc2Mp"
    b"t0JJE1g/5/DQyX5fnfbI8kKUh++c9fIKNRh/61fQCHR2dQPasHKfpm6g69Tiqw0y2oWkcXxSKCAM8inGztBKUXiI3fkWwR6Q1hhkMBY+FvFNY6zT"
    b"90njYy8J2iKCwJUo1FWmoA1ZtDrev1ybnLzilX7JfXQzE+5jk8Ud2XNPUIQhyv3qIjHHJs0an7CrkGxUz6561bPZcJT85Amg4eMTcRF68GER7gh2"
    b"Mg8qY0UVcjp5Lp9ZYF5ZW1+LD5gicqKuP5PQaudQ2PZVtaJ8zIx6z4Y1NbUJnbAPjpR6bPLW//6C/rX4WAtyRP3DHmQooWXf/Z4DtRS5tYTIbxoK"
    b"jiKUj6TJBlqCFC9VTGIyXu7cddEeU9sLLi2Oics7KH+EwQ/2OeOYH6pQgKJ/s7iTmbAHFANX7dSyFYXLYnDCOmJA7Jx7SjnzGPEIQrEv8EN3YbPz"
    b"DwpidGdoRGvI5Ws6ti3iW7HT1THAw+lrxHkPb7r3aVAX5JLmD6cUmYWxlHKQSEALXvV/jWZuaFeNYR/zoHkjJx1QZt51qSLMtpO/uF9JmuCvf2ge"
    b"j4euaozLIHwHMFAlHvwNqiNZfnh0tLht490TvHt2Oj47PR77M3hMEKcRzmgPptRvkIq55xD2JI9i3WKBzbyaLWc4cyTlr26nX1ZYgGV5lw96sHAM"
    b"sSyCv/c6WZyJGhQhmgEKhjeEebmj6XftJbWPQ0FCdxG6tWiDcJlLDAkj9yReFjZoBibpQnKFIEaCjotDdI84oKQW0WvpqZzxrpvY0mpup+r4bmFI"
    b"N1OX8VDKQ1ifjoS8ZuJSVUZomo39agBFPWR/7FDDA+9Gdk/UMKRrG4PgmqihP7LO5AbOFMTEo6PcH/fEocX6wLavTWN3tImCjrwSH/r2QBIBuHOb"
    b"xDoxHwBHpebYYH0ypBEGCaiZuuovGR5FDOfZlNC2Dmb7QPcRVLkGgZ/PvEkout0lNgyZndoTcWoC1OYTcUztzZrDgsBs0sLJ5HKgUPSVIa+Hb0ZH"
    b"CdUaSTy7b9YQQjGkq0IpATH7lchjhJnLByGqpd8hKVWRBfVMs3heIffWRv3CMuxayHgqK0/NlASggLqVcsnr0J6Ds0IysVOAcGE/ntM3Dsju1P06"
    b"VMEuKxYkXESNDRewKL8Y9ICurNebQxkSk/d7zYpyzbdF2pFzS6EFhVkU15I62MTB0BDbYIHgEaJxx47QByZ3xhlGnXfRDdsxWDMaVtlgMuAUL6Z4"
    b"tcA/vAJIdp2Q4Aq6AFd3Mx4ADVmOxBGdmLHxwW4oHJUGD64AeRW/iU9mUzX30k1dz1YBYsvsuNzvCn24aNwBcW6Ne4fOyUCYzxFRE133eEo0Xh9P"
    b"BVuCL1+gmXRRdow7hgdBIUfr8M/n06HpujQlOh4HUWc6bDS5duhUI3+oUbdtyxykORXD1hTON3MpDvY0pnJCdwkv5ZZhEuGOPFJ6hm1CKTT2/JGI"
    b"zNg256bpIBKMNfsTnS3zN3f0tWRxfhsddmOKdW0On+Ce6acrj26ja0S0aZNlgtc8s9Z2DFC07LQPXU+HW0z/HmRp0dzQemoAwzbYHinFwx36ori5"
    b"UJLgoaUn4RuWd3mCFjznfBh96FTjO3ETkXLVAup3VgrU7EOXDeHaZyvEmjajTjYnfG4z6gtyCxKKi5UfMa7bJ7B55D4ivtyFTYY7QDIC60CfcH6g"
    b"lr4nWK4WuDVBfOJO+5gg6Z6RoK2sqRjHny/FMcRSD/s7DMuqUcYgt2eUkNSFMOlwks9BaCrCxMPChWRSpHVhkxHoiRhvBtcgSiOp8XZENobgL4mM"
    b"9/I281x1bXVRbLmBjdDKoX2bTItKoiLhKQAEl0mz8psFYB5O1Rc6TGMYNMiKHh6TPAzdNA6uUYKZpUzQmuFlg98FMBM2wFsQbjYiVdYZ1WgYS916"
    b"2A8VKmqX5U9OeZ3k9F972WAMku/GuWicEt6gpNtZnysJHEgfxwCrVz9HFXbbu99GQazf/VYCiaG3L75C3ePozbPXL758+8YUNh95Q5w64gDQGWtq"
    b"VgvAEsn9vbrl8Gnl8XIbImsY8vYJnIlrQkDp34s6MSa6MtiKBHG+RlHngx0+D8bym67yQtIqaq5XBPIJvMjiySRn4pVNco6bhDWfDhskEuIhwN01"
    b"N++Mu0Dn8ScTL6xIKdeI0a+m13ewlqyprjVPbdDbhJA48QFPH6s1EepHyIfUDkBChGEaOy0CmFaO7O81hMYVeS4ia31Z9hpxPCQW4oXubtOxJvns"
    b"N2yrDFUtKuPSZgHjr+78Pgn5jlv+y+U76q+Qlsv9m/bGkfLcyPsxNIeHCuKeBEfQ5g+seIeJCZxptNNsCqVyTlw59x36gFBJLMIqNQ6KD06P5VA2"
    b"+IXGlbPT46vl5Prsg/8DKN8CjA=="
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

class WebWindow:
    def __init__(self,api,owner,path,session=None):
        self.a,self.owner=api,owner
        self.stopper=threading.Event();self.session=session or CatalogSession(path,self.stopper)
        self.events=queue.Queue();self.html=None;self.hwnd=self.web=self.env=self.ctrl=None
        self.handlers=[];self.closed=False;self.ready=False;self.thread=None;self.phase='boot'
        self.error=None;self.pending=None;self.report='';self.notice='';self.numbering=[];self.job='';self.region_size=None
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
            return
        if not self.ready:return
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
                if not self.ready and time.monotonic()-self.started>45:raise TimeoutError('Страница WebView2 не открылась за 45 секунд. Проверьте Microsoft Edge WebView2 Runtime x64.')
            if self.error:raise self.error
            return self.pending
        finally:
            self.closed=True;self.stopper.set()
            try:
                if self.hwnd:a.KillTimer(self.hwnd,1)
                for slot,token in self.handlers:
                    if self.web:com(self.web,slot,I,[L64],token)
                if self.ctrl:com(self.ctrl,24,I,[])
                for obj in (self.web,self.ctrl,self.env):release(obj)
                self.web=self.ctrl=self.env=None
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
        try:return WebWindow(a,owner,path).run()
        finally:a.CoUninitialize()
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
