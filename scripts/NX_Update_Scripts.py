# -*- coding: utf-8 -*-
# NX_Update_Scripts.py
# SCRIPT_VERSION: V1.26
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

SCRIPT_VERSION = "V1.26"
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
    b"HPd9acyDC4L+PC6EJNoVVjrjM1xjodSNYxUYhTY540WorMc/KwSOepEi//KWMO1V8l3A3IxBmvxcNFXxJbyos68bb//9+Z8+U2DIb6+BYU0S/d6e"
    b"Nnz9cSkMxuRncKRfF9J2qEH8JhCoH2t/8HPUVu0A/JcndfKb87dNtX9WRZZP7+enYqqSf//X//Gv/9Nf//e//h9//Z//+r/99T+CX//LX//j53/6"
    b"7/76v/6n/wB+/p//6b9/33on2v/1H/6Hz98kxY/rX9Lgn6Hv4j7++csd/x76dx902+3DW9nn5Qyjn1aefIrvtPzUh/Z9xk/yK5nGz394R3H8MwRl"
    b"xZTP4Z+itoaGsR6hryz+x48PKy/GTw6c4tNs02kNhuQTLIDgJs2YxJ9zEwOpE5BvivKn1iXN94fl7w98+3S+J/Un/Cf4T9+F/dj7FhO1XQGEhEnV"
    b"rt8+gyZ+LwbV2H4GS1BUQVglnysw7DP45MjHZzD9+eMXe1ug6h3TH9L+1A7Zx8fHz//fPx9fB9BZ9ZPTVOtTFmlWNdnf2v/58+cF/eSScJiDYQee"
    b"PWP/vxR+6AZLKpTMfrzjk7Xg4J9t+uXMv3Pk5z9onPyPn2/3Ty1I+6Keqzf2rO1QxaB0kw9QxsCNXQ2y7S0FpCHwXzsEU7EkX9n/2X2P/fjtS8Tc"
    b"vev6S9vX3WhIgndWfyQpyPHpy5QgCuKkLqKv0IC6yuYCqI6A8Lqe30iRjN/DBgQC6QuwA4QqHZLkvfrxjhG4AmUBzCwBMH6ueRHlX/rGzzrYQeQ/"
    b"QeEPIAe+gl+/hYAL8GQXDFMDfJ8X3cdXCrTA0mH808eXs4AzQJ6ArBm/DvBrOn6XDKwBgmew8A24ao6L94+6jYu0+K7pA2gEJxmKcJ7eu4DBoDoD"
    b"kJttk72/gdD9y9lNO32ObQVydH8v1mNSLcn4p3dFfXwp+waMjSqg472x2T9BORTLd6e/Dw3uR0HzNicEpVK9DUnqMIlj8OsPVgC7oHb4ru170gNx"
    b"4y9F98O9wNV5MH3dGpIxGYC3Pt64M/5q7fvYb2v/aMiXzT8c9Hb23+6P3z7ydgXpM3wZ+xYC7B2SKgn+VuJvjV8h+PxqhCA5fqm8L18M70YwJF/Z"
    b"B9Lnb4EAawEI5y848Zv6j1tg9VsZaG7V/gGe/fJfG81fUr7y8a1+fLt2+tX29gtuiuG3BwBZwbCcqIoWwEfz46ff4dVPwIYUpM7bmrcY0CHf5qdF"
    b"BfT/esrv8f38FTg/BBCHZPiH8R//NdvfDozAzgGkTR0M5Tt8I6ipKH+7o/hK7o/viQEUtvMA2MCXwm8gDwoQ4PEHZ/iKxI8jf5UfOMpPxo/IfkcA"
    b"Nah/d4a3l76HfOyS6EdOf1f+GaTTdzj+iH7tACMQ/BUYcJa3dA0sF01Q/QJtf/TPGzmS7w0OuOn30A8KvwM97yuHxo/fZu8f/ff5q//eOpVfiu9f"
    b"0fmHqqkB5LylBfFXTU3tN3C3SiZw8e3jXR9zCDBomt8LgGH9ghXvvPgCmLZ6E6/v+Zr+ONCvRn9f+fijC769FQL21GRvoe8WH3zPNLD8RslfMvD3"
    b"znjb/tEk62fSLMXQNm8fvw/7vbf+/RHHImveNZa81STvX6CoMwCP9fv3lER5UwDa9bECBgWiCNR/L7gOSGm/jvZFJ37x+I9w/c4moF5nDUU030Th"
    b"87/6pDWV+VEUejLUxfjVy0B+ArkJOBzQDvo8AKUvzH63DYDGWfLtF6N/qG7DCRQx8MJH8O7Zv3r2d7q/Ns3vnv/G3P3b15MAd5MvgV+o9wOF999D"
    b"3/cWApC1+h1Ig7r79fKLKIy/VfvxN7UgI744zQ+HpO27MbxDBrwVF+9EHv/88QH/46eaFN8R7O9C2bTDLxlTgMgXYB9A2xlkyN+S5xso6M9fMwds"
    b"+GNSg+L+paf96BhAVlKlICiXf/wv7/xXHfqLtF86x/+bfvHtDw0jCQA6vAPy8U4hEMzvjRMwhCX5/BtWADgGCPe9pf8G774wHsDe91b2C7DFnz/8"
    b"+UafCez5OQD9E9RFsk2/oF0+10HzM4Dy+IvMvaeVd020w9uZXxZ0wNBuKN5kpgZGgsr42+NvWv3m60BaUsXj1zHf+94KgIgQ+BMQse9I/rvu3Y7J"
    b"L3t+tF+A8gUA6/c88ze0Atk6gOhcQWq0fxeU/3xMwLavO7/D6Y83Tn9vF8Cc8TPZOuC9Yvp8lzOYAd619JsC/FF5v1gStQPo5907YUGV/RFFfzQV"
    b"8ASI/g9ofs8T7875rosfmQ/cWH855G3xu0W8Qbp784TmN4DxPvS7Y97+8YsRND/M/nHafwXAf7TcHzPDb579XR2+iRyo4B/s4YuFfGeFdfsu8aSJ"
    b"wbyRvGUFMaAaU/HVRvePP7odPLpFSfdVzkFUNu0Kcj9LfnjpB/yB5/5mx8e/ZvP3FP6d0cP3MvnOHv4Yno+/hQf4Bvnumz/g269wBET9DZy+/Wst"
    b"6NtHPY9fnvhtyYI4AJIEAvf3lOI7CH5t+u7C33XXP3Kw39bl53+Oe338P+Ven/8Z7vXxN+71xy5jvbuMSr5by++nujABiPkWPoNkeB9paQtA6NPf"
    b"NuRfUOcXdH5z14+3NaDe31RONGmZFBXW+LAE9vs4Zmqc9SQN9lM0P3VDc0SGZT5/Ik1w/dO3z6cIJmHb+gRPGKRqeWA++CRV71MSVebbB+uCQcs0"
    b"PzXjU1R0WWSZb5+iSss2I6r8JwX2qdp74FNECwi1tK+tP0SJLNjHfQBbaAFckpQoi5b37ZMTLfUtkwNCyU+dNCyRtmXS+NRtQ9fA3EiqDBCriipn"
    b"AC2swqrWB7CK1nTPEHnB+gY2WWDx26dlkAyrkIb07W2hBo5sfH498idgJZDxyTrs2wMCKcuf4O7HrzI+BU1mwNMUC6wnwSD53Rxg/Zf/vn0ypELy"
    b"rPk3ue/Hvp/g428eeG/gWZU1SPnbp6mztPj+AVwnGixtffkKuBscXv6yEHAKk33YYAE89/FDBYiBwH6pADaT4B/9To3PrxOr4IRvOZZmWL+a8hRN"
    b"9tsnaYgmMOGDMzRg7juEYMc76DZw4Tte6g9732F5r/19QoCn3rs/vh+QYUkZCDTfZvzds3/6+HfQx3/99Sbo/X7uv/nxqwaN4c8/mdT3VyQ//dP3"
    b"V0XvVyl/bt5UsPq+siZviPkzfD5/Eufz9zVQo10V7H8e16D7p3GI/jwP1T/89PWK6X0fWts0vfzT+yUSevsWnwleyUiKfH/knSQp+/2LutHv65Uj"
    b"SZb8L3341k/4m7Qb1OFEDCE6JWcWlxKyHJ+yqxvvMYTlsJyd2bfmntGcWhAj+8ikLJzILGBt+pZpJEPTDXOj1EwsSYT0KJrk8uImtI+HQsHTcfgc"
    b"vVCLjs1XJuS7RxePj0zpuxGWseFKMuo1KSO5M+Or82KW2Ngqc3Wty01ImGIZdAfTofdHtwr/9eLRI8xnMhMD55lCUMvxaH1Opc4PYH5ilWsuJIVR"
    b"8JYmMCo7PeG5y2tiY3AvHSP8hmymVlUiqvjnMKMCVHMf4cjr5UPyqkfPXF3Cc5xFuEjNRKHefV18xS27E43sQ6AN9sDfKt0fJV7cMUI8L1f7oPyJ"
    b"MBV076O7vEvps806nraUnBOmbXtgt+RUuGldlf29UMNE8m+SHKXUzocNV0ynLh2aW1u2M1TBx7wfTMhOrVibpsvImZkOalCyhflSy31WXTF/XYwp"
    b"wwWXC+6woNTRzDsnM8Fpm16hsL+qZK88MJy1y7wuHUpVSzFB0YDzLjeWQ7jtLtWLl8uJP59wGJMSgQFw5Gix6Vvsud7OyMrv10IcSTs9p8Sl6gmF"
    b"gJYFWqA0xLUA353eOjezeGksvtoTpp2XQh2JojEo0+yZFHuJd2k+Ny46EMQdfW0QfIlMOx6jewdJG399WJjhQYTJrhoVZg+0TTzseRDBY4FwxnXS"
    b"CwJ8eChOCGf6vjuQU2EPY0K99jX2lz6pvdeOyE/KYB8MPWf5LROLfJ8lll1v/SCz2S7UFG3cbzUql5x9ERVH8yWxEAtPYx+JsuXb06JyU3q1iV8Y"
    b"siBLjEjMRIFTjyzLvcdDZFnJs7cHZ7vMk+mhIJjPgXoM81RflhjDHTwKkyW8Eno4P/1ThG/oLhU6uVwiATJd8RhXCOW4HrnDFD2UxpjX1NyYGb9W"
    b"1J3cWLbjZbLjVru/MBRPq/xLXb3sBlMhbrTlk6Wy2ujIveOhFX/huyZsR4NVqMcz92y1LbyRnlvjLYAonGNJKqnQLK+WI70srq8Kpcsy/dXM+qAc"
    b"yNNibmhItKhbRAduSMQ0z9i0DO1qVQF6crxLURZkfqdo4cHmj1PKXlEIKu8s/bA7SAurOJqbZVEQZSkJaXBxiINrgw08ll6juxE6nlNXj81UimQO"
    b"ifm5ZXWBG2LV5YqFXEkOQxtpLPyzrhPpckJO1YGqkmJ5jrhxZe55eTk30H3LSnqwn7iQkULqL8gKYh4l7UVkV+7J+jqXUlxqdlrjQn3TvtxtSUOt"
    b"GbHRVrpJu9/px7i3hX5KFg1wjEZ2FqhfolN/pV+drUWkNpJ6e5YURuPPZY/gpFa91GriNJ66ZvCzvBLk47SZuIZD6WUKzxKnUZmkKb4M27dVTRRv"
    b"28aFYKEnH919kwc7WQpLLXpp5nB0zoJ2TSrTmS5n6OAaSr4n5nYxPYPRxI3vdRs3srs+czhyEuqFJtuqJZ/nvmtU2G97Z08CCkfv1hpkxKJdTvbN"
    b"wrU+viEGjeuwlTGksbnIPU/JDFbQBjdoyFma/nylPZiqkfHCxtzzWfTorXmwchC6OfREWdkbmLPEq1C843ozQ0LaXWQTOvlvelHZ3t2guxM0avWD"
    b"kETsgtl+LgWBo2JQgiVMBzWn+LRcsYa1oHtdNacol8/XCGbTwKei8fBpMYL6RDLM3s3bTh4Nn98ah848LS7ll0XCNobcMTPnhx5HSNZ+0udbrhrS"
    b"/S7XpWt5LNvWD3w4nWemHdhB7q/I1Fcp5kI2e3kO0UjerY6wL9MJzuTAPit94Pg3eDtFD+VBlSRzv8+P54O0faS3A5hh5sdJbEjh7gfnoJQEMfI9"
    b"1Cc8D185KTZh6VL3htIzT9vpB7sJn5GCBhiNHurQoyh9A9+3cXx5u96+9gLVX0l6VB1huNsGIwS/N6I5rmeRVgS2u2wXfSXQELZ9yjCLarVHc1J4"
    b"bzLRms1wBoIIYqib9Hqa59JBNJJ6vbIh3oHvXIjve7LFOQojg5e+MBB2mK+56XZruAnIY5Ws0LeP6XrZdV9EfQeZcp/kJvYxk0wOpQQMT0t/DJqG"
    b"8e7UCBAvpmQjUx1D897VNTXijl+tM+KMxzQ8AbbnF0w7cpIbMOViLOlIJbo4bGqDrMILjUjH7s6dgSwAkIdWI+proC0NBGOY07i2XtqI6E1I25DI"
    b"EWP5UAjLWYPktM5GwgbwkF9h0auIh5kyazypc36uoP2h0/LY0yUWkGPGrN5W8HhKbV3YLeRgktdNNqT5empekGBac+7VXlcNdgKLEuxn9ohbp+s8"
    b"pLpohVTI5t1TMeDV8FTZ7jO5D7BzteJr0ZzITSv56JZXLGlylCycbsQRxPPJ72iNOe4PiY5xdA8gnbZdVLOz9LZKT6mIUWIrxeDeJThF9F7v0sVy"
    b"P+rzHFonG24NGgkk0JluVeaertU51Rk/S2lE3++lQ9OGLC1zhNnpHYmG2cJyRvE8cTVA33iReYdrl3O6XtZMq830Fs799UkXcDDK1wlAu9x6Lh9Y"
    b"pWHvEynPeApP2FRVKpdfTzfEPyVPcSozuzTpjmXLiED5IMFZZmdigVibh22xaXEXyruEIteoqqGHV6M1c1xlKNlGHhX5cg6Py34gYYY0r7E5BCGP"
    b"kP1Fa4+1uFw4ns45WpthYgD1BMdTN3uqm5IOTwoQJB6L7RYDp0PHcn7gzJXV/Iwv8lB1rBedWoqEvlRRt2RWXDPS23iuJmlALGuDBDPKLNH8OD4r"
    b"Jo4uzG4r4kUamR0dWYkfabkeKRX3gohdd4BjsXvP+cZv5zbLXXcD35ZRsqxG7auGG9qOH7RU2IoXnXOePYnUrLGZOjLwGmn3lhUp0FQ49bk88QCq"
    b"ngYedc06B5VzhZlTdnH1EPGeh8JlLLY+UspWCpKcjhJ/MCeskRmavFbD7VVgj3PfEIajp1ulS52CX85IJ6uSMx8u1RT3zqr6DPbj1LehQNGf0aJx"
    b"2ky58c6cbrZO9tfrbManKiQmvBjsLBe5IVtxhlyZ6MFI7sMh0a0gMcAxr2sM/oJrIZwKvaX3K1wUaM4+1qP0ToZ27lRx6FQl9R/J3aHjimWnM3TC"
    b"THc5q+NF8W50lyV1NPCvu4ThBbbw27bUmsYEgfcMg1q/P5r7lIkTNIyRg+EJrZ8VmH89vJjp/VysrPPT3BK+hLrnw+INuUdO3WDEPsZK1xYVIOGu"
    b"48lC0wEtVjTt9aRi4LJlu1Mn3rKoMzVpK9SDE/tCMVrXg/GoeEe2R1SvrDYWEIPz5VXv6N2Xxalx3PpikpPZ0CcOsSbGcB+2jW9blHNdds+VEtFN"
    b"0AXwQL4I9rFDjVuBDb273f1+oHlnR+uUKxzHMHnHUebdJxphfQWW7LyejzSHcgnNtsW5Ojbp+nfJrrrndVE6g3usDY85aIZf81xexaKNxKIOEInC"
    b"LbZvqMgo7iqNiwdnxQp9wZ59aicjUk6vJl7qYrTremKcnXJkmzcYzOE8gFa2QFrZVLUoBE/TTauu8+VEHSOGL8KIUZAtGUHGlCePLimGe9ynXNMj"
    b"LxLS0XYVwTVCGZJ9J4O0+wRhCcBDxbrHrjLY9BzITp5Cmutgp2Jo7qhJh6yfLWR+lbTRk9HbRYxfpXsv25v0Agyy6zSI6MRzIHOgiahX5rHVoacN"
    b"L9KCMELVgoR6pjh+v8RrVUxsleHDmaXdVyL2qyWVNrMGcgabrQDN0uJB1+wB31+Q1KY1ubhuKMMnvKEbJEFeOHEpRj0rmRj3SxWZkbSufSUNcr6f"
    b"p8htgt1TUbdaMVW9oa69VDmYW0oHzIkr6h77WGh4KsDRrNKz6T+dhfAdyzyVp9I5EBMbEJgxb6Dlnuf9MnaJe2PkvGjO7K107prsv0HBt29IeDPT"
    b"3Gth1PGjRmDn1qNWMOTYkIxZZcxtRn8l9+ZZqYNx7x+Md9PbIyNv84s8jdWF1caBV/kwFAL8mNjJ5q/PeubOO9wSYD7QnqYQBIAWelUxLHT9EJPy"
    b"fDrivpqPlmgZ0EeBMeLhW/4wzaRUFmd2P9/3Hu1p9ImYufTKJ3lNx6My4Pm617aYS96evTa/f9xeCl+IF1qNMlJUp9FyABOEAtvDpZ2BS7+4ew91"
    b"9J+l2KpYkVG2x2sEgENieJTE1VcDuDe9Ee3LMoZH9Omjo8ReoOgqrT6YHzIWN24lTp7PLXo6scylkuNUjle8wlvjzIGh9XkeHuhdYaZGHeJafRE9"
    b"8+KRAmRZhHHYSA3iI8w1E1a4yb0g2QUKaq6luD2ZF/Hl6+HUJ7ByvYSNYaUEYIBisKm38o5YGhiWvKHIJmk9CXAAuMLSlMmZB6Dkq3i9t4/JCZBN"
    b"QYSTdzXHy2Q1s9E+YaGa1V7YXMmj2OkmCQtl1CQyBOfEwYfujkkzfNygeNOhJ4PfFEDE87hAQV4VTvWAzVq5qSFjdZB3AsDGPI/a9cewQ5VmW6ii"
    b"2Px7g5NgWIR2Rb30T+oVJealY9pTOVTn++JhgbvAonxtDh2zxUinzlDHXWNKgpJAhiaCy6qTctc22cG5IgacNkTGDPTCizZdRou3L0n8urJSu/oX"
    b"iHaXdLBVzHIR9I6eXGcPdeWaDC50lPEhHm5io1yYDutphuosWvIeLfXEeaWWCdnjqAK63O7TnTm0iWbPwWOe78/jdGNgeyhehgKhxgq7El4FLYQ3"
    b"plRJZpDQmUWhZ0lCoMsTOnezGvami1Hz3tnD1lXnM+4KhpoCyLXb1/zQG8XS+FoJOligIPyiIgTD2+rYMFc82JsJtw07Rl61R1g2Lwl4j4Gp4zhQ"
    b"Ypq4ZYrZcDi6NIsQ0TwA1ncRZtCGddkJs1NAnxqM2xIKY8nOW22xAaFPJ6uUKiy9OOcT7rvzBfKA+4/zZeqJFmxviLnjzFjntTM5NSd2reA7fvLL"
    b"p4kbWERoAhaBuW2KtKU9O3Rja/HJkanB2dlOdE9Il+NacMAX1bPL6BlI571aO988n9Wju08d7k3npPELFvJ8LDH5GVCVth60eDiSsw07qq2GJpuh"
    b"YwPj62QcPP7o2W7KVZWEoQXnN6rP7yaqhmypofuMEugZJmKct+6V7mzylGJIepQQjWWn6eo+18vW4ih+FNpRnQntziRUJ9zdR+UUAs42D0h2Wg2L"
    b"5NX21fLqQEV52e5tuyf0ft+P1xBu0QTTuzvxUyinYKwJhJa4J3xvIPh2StR8T4rw0nMSB1eyWI4gK5KaFZHBJ6r7nU/ON94Ozvz1hvqy8ORSWQbF"
    b"eaVhqDBdOqNUZn12HGE8/FqCS7gd4tl4xbjngJk/9Kp5Rq8YmnDyE7gPjyu7sRDAytDZ7FkMufRaKHNk35vzHZC8dCghez3XYZOfbm6jb76lZccV"
    b"4m5QXjoxIi4blrGFE0zbJXXkxbs9lldKIvJVc1P5WllRWBbC5EQ71OfQmMVugopzRSKC5x38BV5GnVZPiEqxR3VvnrIaEmMohXSTaitDwJE2eEbF"
    b"9GFv0CtSlA8oPZ3R9IYJx8U7p1B/HmKTSGL6rD/EOKa9UFEcfZLbx5ES6DiEXkfI2ogF14f7IEgwycMxoOP6k8U6mSZx6IwuafxakcRY8vtg4D1p"
    b"NtTdDe7zLb4yKS/HNckwWIGQR5p5JZowoyOHOxOUMGTirCPu/lXSlTkhFKk5tmF7XdfKYbgliRU/1WKkUR87YttCuomO7z8bGymq+fm6KeMzvZsG"
    b"TaDxjF0vI1VJYd8dZfl6mN3NgOJy5iYwvxdghG52dq9OnXuZuW3MfLNG2ygqqwAfXgnO5WIngVZ4GRntNLq7RBFS69rnAhMHjIMdf52bZ3/st5FC"
    b"U/plKg8dEOocWbp12uHZs/KWdPuEPvM3VawMB0zvdxeOQ+S8O/s9cm9kwUmE6xBJ3mwQLIiQo4yLeRehzUsvaN40pWvPud/kRe+Qgxw5fXFVcu2q"
    b"K6uerDCvPq54WA01AFeMrWzjwl1JffbTveDQpmBHNqCURR4oQEKOyirNADKXgdJFF+QSf+ebS6teb3coIO3tDgn9mY+ImQMZuNzZogFkUfcuN0ch"
    b"OFdD4Sm+F7sRrIeVbjcSse7MJX21hVDaTyqdBYD2eXcjz5Y5rCJB8VhRSxc/fuR6+lQ1UrjdvRzkCtuXcZoHkheuO9M7LHs+TtmQUiTNkkThvd/A"
    b"irmsIFs926uDP1+m5Ue9Jdo7rL5Sjpb85Gb62vW1CRBIixNmKCxg+0TCcpDiRyexOQjaBrMQL59wBJcfg5PUi7lu04ivObPMzHJczw/xRaupQi3j"
    b"qavyTOfwW/PCcp7BIR1l5tf5VZxBq2B6MHvIiUErldSsrlqYeripY3mbjoXfIz0gb/UV9qglQl6SlmxTWQunuH0Yx1lxFxEp22XoXagD9AuSkQap"
    b"Qn4RdoAGj2dKeKPcZ1ilN/6Wsvyjr5w0WsJ80YswOqpbuO8VatnGkxiU54608yue3C5QyjLj8CuwZtJgzCfmFaM6AD/ZMQ3C1eIiI/MDznycpMux"
    b"JPuticyq0hnxCOtHQoaYpi6Hfz/AKENjlSy82uPB6KJe3R3Ops+lm58I3rP4krOcEH+MGtPDo+THU4Q69qWO8e2+seGm49px13LU5eOD5IXOe2n7"
    b"BUYG6zIi7A1p7OHZ6pmKFKDQ7NS+0gtfRxe18U54eFpQbFrRO6549Ml60KisMlmqSai2z3PIZlWZwRazTouB5ImmJ2eheYVdFZNPWgStnuerwoIk"
    b"MClyGdVNrdun+aGvueVccQqXnm4KDZaf5rPWhoL1fKEqcrOtaQdTAB6cwtyAx3xsx2Lxb0LJhXaFiQoY947GVfSbAFsHVqg4Vkheal2h5LjJrIVy"
    b"FqnpkJqG5eNCuDXnA0hfp8Duz3Xjnq8okvT2MJ6l/YypMbE8O32vaLNW+8Bjo8PxJYTTABEDtYp2UbzFBJneK0YxGZebCB2xIPF1uV0JMdBnjD1N"
    b"2IllqQq/PMNzTQ6Mu6OX+6sqiaNsnOFC7HXzUNUSRYQYWaqBp4o2RlcwjxbGOC0yb/r66J0NiyvdsvCndvRVFSbOHsxhc4zMwgU5S/Q2OHbUBFPp"
    b"c9aEyM05C7g5TuigCh1EbxxvkopnXkoBRQTOsJSCQ2VXu5aoJpODvOBU/ZmfReQ+vVYm3CdQ7SUc8+nhx8bTH0+tdup7rELBsNBAAhU83Xp3i4nb"
    b"y52kX5pC4VCePTJxVTJTfLTcJtakC9ecYj16G3mkDQAB21Gcpe6ZiGLi2NZAo9jr1147z86zEFPNIjoFPAxpeHine9/onBIjs/PDlp87inLxffAN"
    b"aXEMueDO3uC93K2+MvfIGRfdvoV+ZPdmzYf35KbVbtBs6rk6H15ZGmK7bqJxdfz8crYCuTycQdvER712BY04FwV9GsZgpA+iO9V2pg3PMSmPUald"
    b"jz1g4tqmOY3JI5VenwUmd3fvOvh+cy5KEMx+w9xIRUeiRNUMw66Vv8hq4ZDegpmnns2ZC2PMeZS2cP7AM3uLg5Wp0+eFS/h7HB7evb3bfG4MVfKk"
    b"IQ1TsrEGrb/iYtJf20TtW1m1qWMJjAFfX8+Xs1rIcUpfSH6f5+TQN8RlkrV50QKMJ4u14dH9JO4aavkPXoQzb33K1dxa1QU6Ei8M2DPiqFSWD2Qh"
    b"8hKt+95WxeO6NRuys/xTfRq9Y6pJvRbDmVmESOAi+uSExzVq4f00JTcGM93bOCRQt+5zII5IxBuRQZk7y854Q96PPob8yuGMCG9ESnospeujR1/d"
    b"lIC+XC89GjGnTDhf6Gh1DsqIGhxXkeV8vjxg2Syw18o7DJX1I/1Sa8pzArXmb89c7tXMB5PydfIkMQTjflhO6dRIzEvRoQhneRO21yu+yRQToo4e"
    b"vvLVI9XTYwrVPl4QmDoifX49YluYiIUMoOvKBHBgHtfByOpX9OKuhF/eK6VAs+NmX/nX9Z6UxDNRyEaKQ5NhqVmDr8EYbQ8faW86lYBBqiTu6IFt"
    b"wr7H0+TdJB5iGkZiWbrxbsPDg/trwws7gjIIcX88cl+DDWMNrUskejX52K3ZFsGU6mSXPBiYaM2rfWzEy8OGFeHFPaSTJrt8ruLKpvQ+rb2KzSJO"
    b"TMl7yv2MgkY5tjVTRoe4aZ7CVbDOSzJR7d0SqURqtYYKxlXeGFXned0dIjiqtE2UFfVvOZUpkj3KcJKKTsTfda8FDdLdj01it+dNvcPH8qw0RMC8"
    b"FOAv7lHqjaK4HvJR6GTBNtaeAr4AlPKlcIBQjiMzz/0WufBJ58KYkRtYGjZv8a7c69TfcT2kg9HNppCaW9aKCpG4vV+xc801pIh2OWmYpYTRC77C"
    b"zmbBVp7FOGSGpVZSNB468tjCwVMNlduph26XJNncYJejJ3b31Af5VKDzc5MvYGxAYuy1FEeOODU8q8HC+/AEkne+9YQAbcK4gJn8Gt1wISGem4qe"
    b"ehx2E8GJjwJNg9cZoZKSimuvEao0iF7N+lLOaBgXrjNt/YHPxOKILRHJEtmvkfQgstEj2iciPMCE2HmMM8SS0Qs4A/zXFy+5fsmxN5xwW6h6X0fk"
    b"W0RkEJkW6zR0xp3A+Mi4dC8UHRas68KkSl7B+Fi6Ia1w6youzfbq69wGIWafc+Ly4zUDjVof+YmN82Fe9+DmMDB8rRz3qcUXJfUQDGkxcnPWhu8v"
    b"2pPwVbvLnwNJWZggUkkFpqs5qenLDYVtBsUh1oUej/NJTjAfWhwi4gbssTRXHQzp3QHXoSCcYTfoTy4EJUscbc/7Fl2I1bF7DK0nuhhtxwxI319v"
    b"5TK8PO2i3lyBGOyaSUDjOA5XVOvjbPVMUK+1mdcH1LQc/bq8dig83yyDNFplUfFRhW9XTsEu/DXfLIG+cCwhbTB85v3T+ryj62InSXm6lOjpyZie"
    b"bCUcwcb43jeBcA/CiH3SUY6cdr+WnzgcSFeI1In6nLSpdAk0b082TWhxrksmJrFfnhCAKXVX4GXauPlyxSiUoP3LiCZF095wguD6W+kvbu6dhOvZ"
    b"yl+Sr6XS6j+ADZlyrDWtXWcUupMsOtxTcpuP2SeILHlKRIjui9CnCYlO7HIujEvJPxS0DZrOUiFt1O/xC+oWz3oJMqSDOQjtQghhgbP1W9JoNlyd"
    b"RCw1QBexPOqpz7vE8Qj1QkLqMiPeGdtecCao4a16+bvgTAVq25xI545N+BZ6IamZKO1gpjADkjyfrq3tiC/nA+ZSb8mNdoyXvpPmI8Y8SxUvzfmK"
    b"qEe3ZvOQr+rjTgZ9XMhnpxGQ6qk1YbSvu68SDfrS8vUqMhitK0lEdPAlVovXIIQxeqEwCyGw8Qm1T5ny4PqUTedwO7JnWz6pe+ifZptqmJCs5E3A"
    b"jvxpe8hWPvyklsrGlRH2cjSc99zu54usdLyUuDLONcPFD1bjhgcTpaNHk/s319fvqIDGid1Sii09GE8hb6OuiQbQNWEhDD8i/oGI57Ab4VQiWeJC"
    b"ti9hQjROWAmqX4VM7StuApF3AxY240B07YKeMl3yno2uHUSes7vXVdau4kyFSpMVIwKZwITi6azJNH03+1qBonQg8wAPiWjRy5wJ5o3GSkJYLg8N"
    b"dk5Fxjf0lo37yGtxYXJPNqU4G7qe0PNTODE85b9O7YxQD37X7gwzqP7kHJp9kY9a0qVHKdyOGKkoWNACkbtJsR3e46YXHH4CUSZtytnmm5vxInT1"
    b"RokhVq4KMIvyJiwoSn+Tu01qE/scIV2KGVgsDxo68A/eL+Bc762D3Viuj6aV8sjX4xRfBH6KuGC8n8w6LFHd9KUCWnbfntiJOtyrO3EoQZmsHUVI"
    b"UpY17u9Le+riR/gME7Vwn89Iodj7ZB1ooJVjEz8mC1XCCzN0y9MQvHzRBHY+Z07nTJWjy+a89L7zsqrFPxELHemEeMezPPFg/dzm85YHj7qItVm/"
    b"vJRwkoedzaYlPHVSUvmdIGJTg1jFsls+uXTXx36gMDtw9jyYRXqeRcRjJz72Ruu++MU+E8+uy5jJpBDNtzNEAqBwS/z0YfHqGQO84XE5h/XrBiM5"
    b"zidyFV+cTF6TLZU5bGv8MV0pZWWUqJQowGPJTMuyoDQE+HwotwcqkFNvstIzyq1TihplOycsr+rQGgmBDnnX/RYILn4e1dtdbK7ZI2Ju3fDI20l2"
    b"UfKx+PkMYRHUcKdm2jzMx4OXtuG5gYwsmN7SF/ai920bSze6aTkU9nOTnNhAC9Wgsm2rZVJFF5HE40NuceaLOwXd83Jc9usxY3LNGboG5biLN8QE"
    b"W2oyTWMRMuQmMy8sPa2PzpOfgnPHCgKTKDahWIWSWCa2elHYVqJkooxpt5o9rvbj+eRJc7ok+KFSgpQTuO6p6G1IMIdefRxlr3WPP52ibwkeS25c"
    b"rqKusI19NUICNCy2tYBRhgrOzl4MW4jqD9HDa5HseO7CWiSSralHgNF3wRPtaOnqKA/q/Ky1FcdPLO14h9CRcBaj13aqZdP07wupZUSTExAXME9x"
    b"hp/rQLewOcoQzZ8DkjEwDFoPhDVFToe1B2PrXS8m5Ayv22KtEZa4r6eEk6H1LNEOFiVGdAcjnlj+bF+8ZjQetyJG+CutdZcERriWcpcHGpxzdPEK"
    b"C0uxCAw+1kN392TpsqrZmFkIt8aaNzd9RXMs5nl0xTB/PgSys640opaBWOP8/ZSYsj8yuXGz3B74zg7nucSErE9jZjuKWd2w8xTCJ5F1w44amPPt"
    b"PEd9ZDT3/WrwiC7FG+vzBHWK6z0PXcy7Jjf67iYaytPwNRp3WnhVxyLMNKwb1zHTVricn57AXDYIz1/qMcoLt/uRTwnHXGk3zWYvpytwqaqrunG+"
    b"pXtCP9DzTrT+ND9pOa0fJ4jQmaAUyX3nfZrhJeFgapbix5NkRaLsRah6S1g2ojiafhS0hVisbJ6lhOv1uyzyz2fbXyyaLlnlEL1eOMtGQvmoqubD"
    b"pDLsot7yV/hgqyzfjWKw7hugbbJvzaLEcYAzRZHRPbr8hvaeRns3dMNv+YOpzM4/xVtH9X3sgQmGQ2l56LkoXuMNPi726XQDU9HGJsnjrts4kfsI"
    b"kgVXR4L3ZUnCfBKIbUpnEkO1RdYtdKt2CIMynmFE+GZBbYecRPcKmtOhs3Ke3S1xFzh2u2f0tjLAZZroFdzu1Y8cU2hWOVkKxMIs79YlwpiD/zKd"
    b"KoyI0XjamtmStdkqF6y37q1Xd0VQy6g5I4Pev843KLtCyRBnHYbq8dO/8wWtTuaeV73zKDfv6Ux+uRpqSRr3M/gDwHKJBl1/Ec2lUwaeCFaiFpRF"
    b"j19LmsI4VoE+ZuMKgQ1QG1TZvJG0rLcKoKiMfh+wPqV9JRcDP3Vqc7ERu+rto50zd98zjuNYcxW1YoUbfQmfYrW9Xvc+3Ob+0cbEcz8sjb1KmU7G"
    b"eZe/7uTIvlZvKU2NV5+z9ABdRmFmGCqeG4ITVWY8ScSpOsoVbdKMWst3Qu/JBm3A85XlcDM2dJtVyB1SmObRX+dxik7J6XLAGDb3CtWN+PmiXShY"
    b"vXF4AaZN0P4m8Knq/Ro/xauV15jILM0cSRGGNKk0XYtEx09uCPEcJLDQLqeC12YxMU0vf82x2Cl3ajP4TCExSheHiO/7692ML0Roq4xSregNn6mM"
    b"DmH8XHOgpAsfwxrJiC5a5IzqE5DpC/a6NmIGunxJJ/qpMLVTVMzyc9FxMISsWMg/UFa6HychQdElLeVE0zvifHNxkipel0jX7tenzey5aNVOaK4v"
    b"aZfvd/10ma5ieH+O+uGdm6S8zdu2mlZzbRRkI7BV0iEpv3n1YXT9uc305Pag8HrHbp3DZ5pyeUJ9l8HpOnp9t3ONU1/v+6ByB0WXTlZUUemYuTN4"
    b"fF4GtV+Fz6nBTkyLaGDKmcMZUM2q2fc1cplN5V82IpHJ8kxRAayS+iNU6oOtBdZq0rBlmFc50pqmzcGNPaOB+kwTKYhjYp0Zw4rtRwehA0xlafMU"
    b"XfdORynJa3xvndjoXms3m3pmY0htkS5sKKU/7ny8KTm9AWay3I+gUPdTQ+VlEQr5DGssMse3CLumNqsJw9WIoJkAM2K2pVU3oYbANaQZpPgQDV3Z"
    b"9WWXZGepgYWHdxrIHhQEtadWRjbNs6/2+NQ3DJLfhMrBueep3cLq0qYZC08E2qjpSb27ywvLB+gyW/uQ05nmJtD98lKVgtj8dS3rBpKuEmoofT5H"
    b"DgXR6NKizJ5S8UbP5ybdGvbYzy7NbLsq05cprBRXJz3TuT6H6I7u/Mvql6k8KXRHSIvxgI+N0Dbyzp+gpSB8reRd7XqFuggw36S7MgIPKbtBnUKd"
    b"OkIqXrhRNu7oc7eCoFumirL1ynwhQVmGVP+EmdN27YmRuK1PQRBCVrEKmmVBwjNUnJxDPpOVl0dMlEHTBcqymRRjM2gxJd8ejkP2rnUcBmi0yzhU"
    b"0/VkN4Kfdu3kIcopjQK3mdjW0l3ISJNU7U5BpUIKuSX6xj8fASQW+sJqnPH+DyUZBagLyrixSxN9qQXcHZGJvZvHeTNc7BpfXlh0nUY2PgW7NoXo"
    b"aItuwHCna4LKzuHbgJ/d6vbM3YuZ5u6nA0VUfx+7wnyukpE+QFez0+5KaZLzApMn2uPEAyrTap75mupgxO8U2MUnUVsR6FrRetg+i2teZLaaCjky"
    b"inyLRhDbThtit9VStmsbWuQm6dcZ7zYtq0vrXoLm2NtSkHovWrB2gajOba1MharVZz5XnFyS6jZ4vjqUKr3az/2nOt5EhcYokAaSeBMtztDc8m6a"
    b"Vcc7xbG/bJhWMOi8nf2+EEb91SwJzWHX0g+IG/ycMfsyL62XzpzQ8J1Et524ubZ3Dm6wpFOFbsGq/DzH9su4n6grX6wJ3+yM9ATNyuW77aZSk24D"
    b"zmDAporrEXxPLiXNBY/kSMZN1xBEvr4ME8YuRZUQFfCCcXr4Vslv/MAHAd8MqNYa8aB0qHUjz3QlAdmKA/MqVevmL7o3SbkB6ItYBDtXUkTcruWS"
    b"qJzsLoHkIIvLdcZa9Gwv3RfJ2XXKBfOlzH9BCp5k1pk2ag+ivYLmwAxw6R1HxqOouxaD3YzLApils4SDvOjFjTNAC5CGR3qyUa3PtoTHLcEs+qGX"
    b"jhn1eCGI54czBlrfSPKLK/i+PNn+TjcQolpxKjmcY1+cM3xPl8zG59FxTC7ILaTeX2jECKpyeRnQqp0RpsMmzjaJE+K1R2CHEzzRR7SzVxxazpfr"
    b"lTn1uZI+nkQ6qhMkraiCnhQNEt1Y0dWAu3omesLhOQA3se0YILgPQjmjINUjgxN2q8cFy54W4nSx7sBOoni1mLtj6qOm4wYcLXP86/qknsI+Htl5"
    b"I5u+ncYBNLDHuZpNhKDuHUGc/TDtpYCnCrGKc+08t+b2EAwaPWIaatD9Stm8kB66b29KQGJDrabjjaG3itR797VyMhKQXX+1XvBzYZckbmZzKLC8"
    b"UauNQoazuL0w93ozVePEXFpegXOiVPvEuCUMNIVbbAiL/X7V2TMXir3Ysj5l3qQ/lNeK1/aF89tnhrtOlmjagEJaSD0O/liuphkLc2yDvK4dV7oE"
    b"LrVAB6YfMLONmLobax5saGtgQHTHkuFcNgI7ThfUWc5pNjzKI/IFYcaJPofS9EJaYhCEpCuKuTiLClNGhMOLVJ2LRolSbW8xisa0o7cBNnQosrZG"
    b"jmq0fNVpcn0DLB85kTaHrIvoFHRu3+m27rg8Mi3qROk2OXeheNLrl+9kVjiLT/ZpBXxd+3GojQc/10coCZUVbFdjU/Fygo4XKwSpugT9a7dtPKhM"
    b"4TjZArOKM5vbKvsoHcYY2Sri4xmBYRoVrgsVPyTYKrqnUlcZqByu6CjJeto7ZdcP8URGT+2kBLbTG53FuUYMGTkNJlfHXXJXYh58sSnG5s13dn8U"
    b"GtOdN5k9RHudtRnl9hdRPEJWOu+nWBVYIWdkOBtYeeSr+ow8e18MnJJmxrDWn0lswkeT4HQawC5TcUgs4QvtNK9M3J6vl25VvrHaljkW3rX2DHOJ"
    b"tSEQi34nAWwoaRTpxnDDqhRfOzdBH8J8n46jPz0z7Tx2cxndV4t79IIVEbF9luiHYLvXbiIRX8Hu8WpoG6url9NtuA8LP+KVqsATMAnfGlcMwKwY"
    b"CLhDlpF9Wq4zz1VWU2UFcgK0lkPHJ6hpa83hlyRPjKY23YjyTn+TkY4szmnCOMIq0VpOljRI2EumCXdbzgcJwaEeNW/x+gjIfXNQV+T8UHDWfXfq"
    b"RkSspYAdB+U8LmIKZX4WGl7Otsmc7Y2MhDp55MrdC9noUh0K/bC5OcrBd4tDCiD9Jusncc1TckMU6+1arVzempcQx3yPLXBkNCkxFCIm85l26gPG"
    b"VgtGz1OQzTwTpVem1pvXhpzvGLcVk3nt/MRURx5OEk0xeJmDYmdYKBQL1VcayTpBGOYeVvgpZ8n6aFDcqr2JD85XV99aw5xS7M4FLb7dDqdyMHdA"
    b"+YW7v55sK6y421xCWm7dyqBsNNsjs2KeFyOVNZ3layHEdtNjJDLkZhx+NkUB6y+T4Jtovo2NjaNJH22dhTyEBx3f+9lmIAVdTHJaAIS6r5gUEjUc"
    b"x7OTTXD3uNGvq0e5LwGffRfl6py8xPnc0xrMuwWLDObLb8iMV+jeNB3bLeUZNTWKOhcThapi101tJhVxagi8rtDrMF1rpGQvykNgcdVuAqXu/QWA"
    b"/+6hocOsgD6IHCYJ8irQotuxD9FHvIVZCUQmSzz0HRdz5OqZ41m7wKmQ5anO3wP7HGuve+teS4a6LJMPqayXZmH7ilOlb3C+2zN0iyQu9Uv1MsSq"
    b"n13Dwgz9SmpJyWseODsch+JjPGF5p+WGKel+7KywP90bG1Naeoh77fUl07DqljGsV5lVxZNYea4bZ9PZ+daerYxaW8+UlfUR5UbayJcrimhotqCz"
    b"ESicnR5Hm7mjXnd98bzE7cibuNXtItn2T0MsT3ggsJ47shohkIVj+Nqjfb185MFLSV9MF3JQSfwBVblhFfcoZTjovK6V0p/XaYSEONQ93o5cTVhh"
    b"+TiSkI+M/MrVzFWLJW3zrmHJQuXV6VgYGe7FFtNJYm/CUw2rqHcl51lIGkdP/ilQV5xL+YM6q4Tt0INnDsj7bYW4racouQ0id7nhD/dAPMxoqyR9"
    b"cJhJZfhZLuC0qNIiOYlwMUbutNzSaxvNyXx2Fj0kndtYExQMOKzzJLO1YgyjNacxoawbAx2DKyzy5cYccCN0jcOGqefjSnFPBxK9GweAarFnJJOp"
    b"8XUmF2kwTb/LkfClUCdp0LhGIEWOoW/0jQAz8ovSswXZoxj1+8eLwfmb/X+TdR67DaJhFH0gFvS2pJre+8703sHA0w/ZjEYar2LLSSjff+85ESaF"
    b"Lxj+NX/S74DmRr99dzRk+L50WSQkNfLUNXncIiugnmnD8PFEAa4FTYXBThXUnXk9btlEb7HB4ZflHQsvag5/WmTRDV1XZQW53cCjfBjCbY8E3OXV"
    b"LgoHXQ0gE90EOtsKAQLyCZHekqTM8/JYV1U9Hqefl+mkv4v6F6CjEoh54TR474LDOfnNq+pdRW2+HXxTluqCGzs+ut5huhBXm1fk7HZfvWqsgk1l"
    b"fug58TNMVtJRyTRh2KY6n4/oaxUXT+Ob17XJOyQk9M9VPQkuBVZBc3k6hvuNP6fHFd8UX66McKjY+Pq6F8cgnlXuVGUrvgKrfK8BePorNwWu+54R"
    b"eXJdv2VxxRDDbhAhHkiS2a6LoamHU8+SukxDnVKXuTUUZpVlBXN4wxDbZm0MVfjIssxydaaHetSRXHuutg+rssARcSWJlxfVv1oZPp5i+ZkjIl2U"
    b"AqTRgwPaRcwkr9fEdrNbqwbwul2DF2OdDsjbzpKQeYdJwOCPHI7A1Bffxzu1efpIfwwvCPxAcITadWRGUEhQFdHvvu14ck8bfD76I1zB+xAc2e5c"
    b"m2XeU9Xo78sb/QsUfPl7yH8fA+wqjvn8lmP59zGp//mYcJX9/vPM/P9nij/W3YXRXTaJ9mqkn8Q+TohcV3I3NOOiBuN3Iq9W/pxiZrhNf4kcwGNI"
    b"MJIWLUYnBoIrLR7LMc/kBvdh4LDmOZQxl6LRTRTBjBVag98kpLuz3HE2w+hWU+XZIB0lMY/gLY7Afnlg8Gtef7KKGAIZ4Ct48DfguoD67U+2TvA9"
    b"1pWtHHrWC81dyPUP0tt6pgMU8j6zcvNPkY103YvlDgxXKys8vP3mvnjcidKJhAuETq/e4E7t6SPZY5VJZYcFkSZQH0MC4/CeJ4jg3OR7noG2wK+C"
    b"qWbomW209AseB/C9bLbT+Hw3qXpjcybH/rZl1sHqhXgWy2L5d4m1JdbVpDNKBV4w7eB5axzFubPD8vZ42fMfGTygRfQXe9RcR+kYoXkKQJUc2bdk"
    b"35+6d1vENvn9tLb2McZhDyHrf6iFGmrtLbCKx2t3z8HnMAOwSEkYEFSqMUQcbtS18nunuk0LCX3RqVzphKmAFm9QFEy+FaNCBJjuTXRXFvQPx9pb"
    b"qCkNV00qV3VqZb9zztpTp9zZqEA0jtJDEzRskTW03kAci5sOP85II7skbAhnsqeD+uvzR+nKOg6PVfVq8jywSE07Lh+FD6nF8CPV1F5hlXRGSyuu"
    b"zA3AflREcwI+mQa+zIDg0iGixRlVibyQS1dDwz0DZt5c0A4dt03EM0Y0vL2aZMIUe58VIQ82vYumzCzpnB7zX23vAYFKL9bmwhwakTCkIQcVOBIA"
    b"XDL2LetnGgYaYs6tBQKu3LknLzq6tCVCHCdK1XHuN9OgLZfr97DaOx+adbLaFvPF2gxNyKW32qmNBR8z/bRyJW983pdXV9GV8PkwmPp21wy/C2Jy"
    b"lF50+pJs78r9gVvIKQlT8xDDGja7CRDrSF9ZaUZFl7+y2MAvmZGcEe9NxFKO9oUVZVxlJCA5WMGsXkF2zqv224sRL3bO5NuRxtf9NpHXlb7Cdkwa"
    b"00x+f7Pw01fUnCDqXAtxXBz0w9cp+ncVQRi0Dvq2Jsgt2Kb8nDdrOZcBP6wg1OHnQO3Ot77w7TBngx21/3Mz+3cpHCvYsaF6JZ46Da9ZnoE9S7wW"
    b"xx4Hv/WgNrqyS06ovqw1cAm+yZBYMGM+uTDELSfkIv3LMaQ5e/sRtamA985iN1c2jAeQIXCAWGfPefPfJfl7lWOOkE2QtowRyWtoE/ToIagXYZb8"
    b"YVYo8rvg9MlMnk2KZG5P7/m10fguSd4FJ5lXVwPUqkZzrh9+8l4VV0WQ5ege98BKgZZztPDnGAnVMQCBFgFKPGdtNvDSar94x9OX5fD2Q2tBt5XU"
    b"SYZeiUbXdAIxQAcRMGPmAK7cTaLj8BS4PvqPaTxhBZTlwUNEdOIzAqJomJA90BO/mx33+wtl5k6i6RIuhOmoRAfCgHeDs1yKYDq+h4U+gbukGwi8"
    b"o1pzmBosqHGaDxOLJ6r+4WYoIOiWiFRg68cK4LjBQzt4rF4q9c62+RHiUZDPOyhO9zcWkwestd2uHb80QUMroimJDvsAgp0RHRX3KBYot8hZGF1v"
    b"F8JGHGZ3x7jlMiycHHE98x4FT3hjzmaioxpQrCrP+3yP13x87oB1+Bq/kBE+ukTH38xPCVia0SmHCSj2fGSzomCMMK5SSZzOyM5oU4s3rKORudet"
    b"0N3yXFJlCjAQwcp7omZAf+I6wr7y6MO5fte0BSYOZZNjBordebSL94FROXJy9Qg6pU6LOv3WaCUbMhq9wPEFI4kSjfcZIKavpn7p+yhLj4F/2zsN"
    b"uM+F3r5iGRiWDSy6Z1pPBWUs7uPTZDNGPn0mcXzBIDPsgGrvPlnsH+ZrDAHeCroFiRrbg8y0z5re3KDaazAYCpHI5pMZ35cOKiTJYx73RrIMaDZx"
    b"6fQi4SE+jMYmQZ9E8fzWfDJ70Rp5WjEoGD6xb98I5CvBl5ISdU6y8bW6W+r5YbEn5NGW+Ylikwzb5/bUHZHQaDIkNorkng2IIg9atGKxtxBm9+2Y"
    b"jM1MdqQg0uKL76kHiNOfEbhAH/vsNEJbD25ZEtVMTVlrN5fyOdid/Wcl989PurafhTFloTFVzGy0gzV15V31M8wzWIZUYxXLN960AcxRc5HbS8NC"
    b"HyVtzolpP00aO9xGYtAs1dtYMbw1RfXczlsaL3AYpYCwztwfnx3mNeatn1S4X4kJCEl3AXQz+qllWoWiQsvQVSTzt1Z1FHUthNew219TfLHmxu4a"
    b"U7iuE4ZXUhmuaJqjGgyUAz5PhyKHOCm6E4dV5w2/HT5w49zcT3zDfbV/7JZI4iZyX0xGjUS3kazh0UTmKH35HM80m3SeKWaz1r/xfB1TXAkhlwej"
    b"5utD3IXLPm8RFxpNJ0R4ZJXf/EgVC89AHTLdjIMMnuRJMwpUh0PcXuDryBl0aCOT6H7vztTbpL97ZfdqfcC/vXfFJ47vKPmlslBwBwIILbpaIk5h"
    b"e6ZqiS/r/XKAuX4W7gO4NO5WsG77lo/pTON6G2KPk3r0iyzvwFxrYP9dJuZ90MOTKYACq5PCM5q02btf/OSkNT8MU3drST3VEgApSB0aNCJbXN38"
    b"pt/jkxsgXoKgWxaFPpceGKH+D6K9zHi09l0JZg7hdVicvIZ7uXNmQJU3O9GSEvS1Rg/BoAlci1rLVuwgo+0FQm2dQQVQz35UR2AAj/wub4nO4QVN"
    b"2GBgqcsYRJD5AFzB6FQxSXMJfCBerGSeEPr0UHGFgD14DuCk9IMSeefypCq5ekwAtNhJ5ZlwdGv9rCXF++TDLVjLDxj52jXVw8In/KrRkqsTix+S"
    b"IcTA80Kp7PyiM0hSREGDlFykCAlSFwW+z7/mA5L7DgJMKqN5MwKsflkgUKAg2bbYim+WVJLFmuZIFIFd21ioxO+/0igvAgI3M5VQ3EBGGn+SDEwZ"
    b"IKCo4vxeIUEWiIWiCbqTJQhT5eTRIXhYryHuVwqAvTzuWyirAkIvCsPansWV4zdaPp7xSQC/tOnh5rcceadtT52ykVAo32ytgmxAEd3P0D7oUW7D"
    b"0qZjO5WoTXbVop2XIdEYaJUc/4BGqlExt6AWgsZitNimvhJZEVT0Sq2QVrQmpoEMIwJgrIX4vJmCiojr/ftC7H7S1OmsEDDxuDZl9cZ8JI1AKcKE"
    b"LV75qeVRo30aC+LYbmVgBLejMQBI+bc/VkI6uqofpInbgVKnbIFUydD2ioQv2WxwpjYN4h86R9Fz6Un6CWYFbz9c/HUNGTpAN788g0pqNC6g78pX"
    b"/Qe6tUnfYAX9WQd4RtIFYwdvNch6F+WJj1uoJGY/TE80UVKfTeWcBmvnkTWYCZSNS4Y3aFsiWWGThwAkB7s+LcM1z1IbYAzeJL+OrBOTQ6WsSc3r"
    b"CC7/S3LA4agd+Jn7DNi6o4hfg9h+yicVZv+6i5WOJ56uVHkil3zAh8YMo0VWfzJ/wlacAS17jTQfAa5UXMjbsbUiI131/AQAPMb2m6bHdWPnzFGZ"
    b"RCG5/BBfkP5QPF3K8NkufJCDIEd+eRc98/BuoM9WmMpNR7skgmUCg478A/bIEoP1enF8+kxljo1TQUBbXSxZeQeH5shVhmvdwB2pY+DsKyclz+6A"
    b"4UPIthQOb72Jim3kRJoxAMotFH9uh+uR9su1TEi94e4fD37X1NKridFQmNcB45YXNDHzT9SXtX4XfcI6NFY040ip/fNzDBs6pR91SkFIFcvZ/oz8"
    b"eM99n8TfIABnvrIgcO8aJahn1F0K2JsMFgB8DCMSpy2XGW3gbzsgJLReC1QU5t6T6w6H4WX+rAoNIIqW718gaFZd56I+blKB6bXgSMed/5T4y0Ss"
    b"mW8x5nsMvWn8kB3n4ZlbR/apSDJm+RhjeLb5m9gX/eDGAP/saFJfmAqv1mNCRv+RP9J+YoseO7JauI0tYOxE+I6PuezXd1S+3SsSJl+0Q1LPWc5m"
    b"qvyT60SDlsDvs26z9L6AJ0vF7s0SRfljhXdRFHRysEAOPbO87ez6XaBNPaGH8JIB/4BiWKtBpTC1UDAGGVfbvTx9Rxy87FK0r2q+J1De3haiUTP7"
    b"zunKKzxOraks3WD1sMuT9imFEU38SzmcdRWIKBoiU+4tt3nxvJf6OReQxmu5xLXgw1nYVpBgDHB/3U+vcJ91KsYTjzJsLYdqCu2n5QouE1+jToa8"
    b"+qFXzSHDBz1pJtyfI0L5jyA+pKHzc3W0bczTWbK0s6hN8xo27kf/SKEuf7TPj+J8lXp/m97UyFjRc+/a8NL9ikE0Wv0Lx8OizVkPRJ6Enuf8HU+E"
    b"+96Hm7v32H19j2vC4pscSwBMgRNJ+WMACO/z7Y/qNwz8cHeRBevIN6d77SorXnAttLcjQvoz4FNHBB8mJZE1XUuoL/y9FxJr6rl8yIBvQ8isWwB5"
    b"iuejmxDxDU0Hy4BKXH0xybKapuXzLuacKmcgXBe7rwSZWA3twxwNFIo8m2pMtpyQky4zGRUIQqpe6CfbNdClooXQyqyl5dNFCVrtYCR4OWi22Zny"
    b"v3jL5mlabgYKPjSiNsuXTYXtrffwJlMrmsT1iGP8C+zoTK/PSAe5DLj5rXC3mJ7jMXC2YJz8zZvfN6vJQxZFeVuMzmrE2oHHTeAUvkGUVDJDR2yd"
    b"n2qe28vWH2mQcn79uN7hIqtolnsbNUd0ONPvrXj3Zz7c4qctePlalZJs7uYsON8S8SPBb5PjlNhtBQQet6Wr5+ALSC8ZhqUNAAGJ3iMrVhThSLcf"
    b"53x0wyMaFEEQv5Pe3hSeXPRK5yRtS0tDE+bo78Dwvw8ikP7GenObe94hfXFw90wBU8RbaV20tve5n8ltpQxMobPLxEWAVn+/5RPFSV2jN2bXfZOw"
    b"4coEEDD0BFyBYQ0Z1u5EDyFGKNOKEDp2IzuawmJAtttaWkYfxQsmbFynmrb00s1lMH/eKnKmj9aRl5Q+5Nh6ukAlDhTXlq2njAm3WsGIDPgG/e/R"
    b"iqL57ERQiSrugy+4Qre/RPJMjR7Xm9g3vcNTAcht7HvUmr5MzVpUzoVwm4vX9IH9CnAfL2AkE3oVlTjJgu9SV9JNmCdU0BAy4BN2Cs0AM7FpCpv4"
    b"IRDy3OA5bRqD5doQpA+1mfjskqUfmw+4sqUgrpQP9fM1l8tag4D4Id7WOQpsu1qqbc/1/frdSX934f4gEjuqvIHUBycmKELBzgLQ3g7rgw76F4AT"
    b"e7KcQVUAK30d3R50J8YcPOIgt0NmQ1NkExIYvCADZB19BOfuv2QBMMhPsVP5ScRe6pxLgoUuENeCzuA2pXu4/P2ewEsN/bmynwHzS8vEAKSzcbE4"
    b"AL6ln1RM2q7+gIdGda1oFpQGduwpfZa51MUvj0MhTdKpbXU9W17rIAxBGej0ZLEkWst4JjFwjg5KSCzo914NMqNq0OicMeCBMv1590lJMmLS2zQN"
    b"us/VCseLRdbNHs56SRZsF/aBD/6yDL5xSpRQEUeOqJV7umscjH3sqTKECsXHufXUUnt2G5qTarSDvu8iyBamgOqA/mIAGXucvedZNsRcszLMdGrh"
    b"4nzJU8s73H0H5fis4bJXdAaOudBsHq1jV15vR7mwGc1OZKeOsp0/x9URozZbUMKcuEY/la4wsuNU5oBLSCRVHn+UCTG9ayTFSj9F7K6LMW7QT/O5"
    b"t4gDl6tGENvKnDILNTUBTA7ZURX5GoWQEFIL/SKn+2aHfl0kdX+JJMfVv2t6FAoOM5xul072WSREMEHIJfmrESaZhVQd36mYzVnISav6wWDzuNza"
    b"W6y+3CCQLltVv8iw1mxNX1uUzjWHTyodKnKHOEXIzvp2Mt6E59uTb4+70fhM2kPjBNjpawlpQddjzrYUgUkDmiaVwH8aj4DChQRRNBI7a6fUY7CL"
    b"zCoAAz+vrhhAQBTNUGMBOy4/dk0rP5OF4TG7dZpRNUs57EcS5FMTnoKKL286ReENwBgpMbS8Eoloi1Djzihlk8++tFwvLlrskLfmXY8/PQHm5v7V"
    b"2N3n+/QVa/GS60+H01wCVTW/vP7V5ukOfh5Fsz8KS+Gyx2kWJe5tP6QY148RJkSyLhpzz8Tvume5Mc/2+OhGFPkdkV+xNxpLmsr455Qn36PCz/4h"
    b"Me2OYy5E1m+5HuPU33FfScu5pKAFzxtL63Cq51hYOv5GNVgQM6X2/FDYNNChuPvrrVf/McJxXa9hyFXkUE60x8zlZObXkKd+HQUW9RYQhiEYrejv"
    b"72lcmlzlsQ+U69fXD3dk9d1LEeBwk3tQ5c/+oY9XPTQRceXGeINrj5aG1KVytRvQsKEqwt3wGgBDGUAIe1LffaKOxRAdur6lSlbI8vXhz/grU/BN"
    b"FyP0Bx2qHop6l7ZukNz2cVwmuvuoabegovrglbmh/Jm9Bo/uPupG3N4aDucwqFafkUZDogK4jCcI+wfQZWNbOLar/uLazRkXFghSsygCxy/J2S6i"
    b"VLoW7ie7MZrzDKc/71CQ3b01KbXK7V/dIUWlxaOhurRnJZVMdBtZm2/4lMqP0GRpz+tuYhVssnhbUUsEF7XCpzLyV9lFwnplWgU0guYyYxVXns1C"
    b"ZMiGRbcnU9jD2HMDDmHOyVvXhtv8T8zbE13Z2Cz9PUsiZSKzAIeaey7dyqY9sm0CXLc7fODpQyCs+M3On+R+NV8hrGP+zbO5xQXxYhM4lxvXf+uY"
    b"E3c7G67aZinmynwYIlZDrMV8KOnV/a5WWabREZXllyDXstzG/MYkibhcZF8jQg6+pwmmsPDudGtIznvYTeD7yW5rII6VZlgVu0rPygxNz1/7zYxC"
    b"R4LlzSfr1PHItIoVf9jH/VwuiXgPQOhGCn/vMu7NqZdnB04f1xhAfkCyQtbpPUVjRFC5lZs2HBLgkVpZKI1H6C43cH5sTOoZLTjWxkw/1ELRZuIk"
    b"WVaGVNCOttrx4A/RLLkrTT9lH4OogSjoaeqRIOiQ5AvZz3MR3r2KmqWIGVEnN+GIB4EpdyYZ16el6msbi9KBu9wCfi/CFG3g3mLQ/j6T5imv8cBz"
    b"nu5k2Nuas47IoF9lOFvzrCIlA48HsjwGglySsrMiGlcGiirk7j58xoLyu/mRqPpwV8CPRTQFVvDjmzPhVf8QBC/BhrPvrd5b8K2GtI0QHKR4yFZf"
    b"o8BAKv2QUNPDSQEHYgxuwq+loeNU4RPz/K74xhYScnRul3aQfsEtt5FR2zuLLAUCZJFZ1L9FFJdgfUFpaojHCX/yhJayHoaOlRrAEeFHVQI2BZ6E"
    b"mxfyswQRZmnHtxcuMMiA3SrQklzz6Ffopiel0UZ6ueZa+xvT8eeKNwBwFQm7bcxxEyjlYEj+uciGVZWJI37v0bD1wcBDmCjka3LqtcnxmxmjAEFT"
    b"2/DKPYqvEzEfICIqnL5N3ncogO++uIQj3psRkCgMgxa6D944rtckwXbDbkEed2aNWWpINwLPxqzHcAep7nAZIwx1vX+hooizDAURIGZw47DfvQ4b"
    b"N2UuteAHIOCh0yVILkFmdG8xc0EK7IfdhyoV2V/XLwAB0MgOvEFR7s0JDPP5foXY+/bTMMh9rAMDESdFwcXMa4QW8MuJ9CrQlHd1f6s2NFUBqXty"
    b"926EXji8tJ4rTlAC2bR58Vz2CxlZ/irjYpFtXsK3OuRkzPntJ40WLIKqfRuNA0JC5cpPT43paVv9ORpvq4WI/h6jkM4LSGUZPKO3rBOXbOEgjAJK"
    b"K7ZN6w1O8pbBa3TYSqleqSmf9HxVbhLSKflou1WdcPN3C8RzDACXvLy3bjf0RGo93xWyYYAkh+iUIXQ+KxJ04ZPFcGQG7tum/B408cT9Kk6H14wX"
    b"Mq0QwGyU+zzf1Pu7aeSl9rC7+V5/YfdIZx4OxPQdMO9GJ8OVuQF5pViP56RRqSX5mNLLyworeYes5TehSZZIhT4R/NIfAxGcHBLyOOqkWbcwFZs3"
    b"KpN6O/THNz7Ch8JSw59enoTVb0ggt1b5CHdh7Q92X2wREeCcfnMKaDGMErjzEQh9yF74zDzMROsOhMq9pITeATrEeLsPwQDNeZnamSbhswLBjXmh"
    b"AWu/SrYYBgCLkiAHEgBLOfuVB9GBB1vrAQmHXYSDLJ4VNxRA/B7PhKGq8g8yfaPg2iNfPFTC1umCIK19fnLQP6kaEQ8zD5E0pT1nHY7udX4pQOMQ"
    b"vz9uVUtwXjKLjPpFUwUC8D5oBngukUbKTD+8QzuL4Bh+YkOk4Hcpw6nDdY3hpmt18SN6w3fCAgArasvR9PSAuWT19NgoPpZCz8eoY/085Hm2MCn7"
    b"aGxe39Wf0M/14kmUNPSZnjVFKsuPRUwWv9305l2wgiii/mEuBmURqmCFzWbQVBl/l+EPe1lLwbrTeOukLg8dJAHnGYbsSAMw4HDsOkPu7bqFfr0f"
    b"FqjuTmwN4VyEKnVZ4v3kxht9x2FuGxm4hzHEomacWMnmS5a9PtL+jlgavwIwvAIGAi3YupAvudL9y3/aGcJNuGdEWPCnBlsHSpEwhuLQcZVNfbJj"
    b"f2+sQWNOX6IM7g+2M8zI46q4u3U72nijQhXfMCt4fVt2gBRGf3lgB+faNqa+XJCiA/zFtRQ9Kjzy7VzIzfO1sFy20qHrfrB3kd3P0b+UfOYHe3Ir"
    b"uxv81hv7ncrMZMYs14FzzeUpr0v51SGPrvzm8CQ+3Ev1J2j2wkB0WkcICrp/ilBAP0sukvWt73WRZB2SYs3wi0RGKIRuNtEqBWC//lzGcjdoKJwN"
    b"pIutxWksdPlNEUaQgF6JlU5UsNA7e4z1ywjdr8b8jIZJXXUrssW/M150Hy8prmFhjXzcM9MDbKMuWvXDl6gwvV73xXRlvryrg/WVU1q4qONWojNh"
    b"Y87o19AxPgrRocXJb6h1VG6WteBy4G2CU4irtOxvrvoZ3XVWaFMDeoi1xpQe49022UDNXrkU7e59SfPayP5+NOnLC8OtvSnpqOhn/N7BJkF3LXLj"
    b"z55wlf4MpB/wVK7VW6H0VAYMxrjwA6ZxfT+2NYpYQPF5l1pt/PLOyLZHIYVHb+JvloqNLnmk3KJ1cxuFKnCRFT8uXmGuQQ5Jju6a0kR3Ozxz7rSC"
    b"+aQFnyrb55pSR8hOIxQEZdyXZFasylvWAOFMAv84Smqnw8D/IhM+Ij5StmPHYJGDEqnBfuX6fVovy/z+/JzaEA1Gg/TskDUOsYnyKPKlKFDUyRdk"
    b"rbiCB6gt2mw4nvjST2bpn1dHx5fGq53TQInyj1SQbAy6tGEHz0/iZEPnhyBvqtayZC01y/SAqOpWeNQktXsmSUZH+sBXwBS9h8mNaCuAbmRqpV9b"
    b"XiGh+Q3IcO6wWLMxMNQs8Hx3zs0ZvljuzXh3TnWV104QZdwk44oj765IhI4I/6xzbaBBHPPmLHLtWPqFFoIPmdkjS5KFrTD4lfWN8Cmseh+tebOV"
    b"+cBFIc/IzBmeTA7zZHYvjue3WefLVmH4sZ0qVarPVaWPnJXNNPpSpYTP5LAEDd5G5QEKAbZXM832qc5wj0cuPKnJMlwiZcrEoKvsNoCehIfBHV1N"
    b"0Tkye5AFbVFsl8VN8vnEloFRL9kJ8o+7pVPg7dzqI/U5y3mQk9DiL39/OVcnZx/CB9ZMwqRNlHX0oZACkQ8l3ZQ4wbxqI8NMk3YsHuDp80frrkO3"
    b"XFbUztIofaj+/o7eM2Q6QH1zEoCO9kd807CAlSZJrgj5dudzOs3MYGbRCeEH8HRs1NW0kKV3l5ovXilAGioflvty3udY9AJYIDK8wmY3k7bV7swb"
    b"neZ8x+i+YUOYiyJkP0ZbMA62POQODKixRsP1KZCxMBkiyzSdyCKHC0T8Z+M2OC5T/1EEwnPSj1K/drS/cbM4/uvf5D2YHUIcxEDlPPMdMVW6E0np"
    b"y1AlzVjlbAhTfisqWyW0JutH2Cz70Hxsni1AldIAXmI+zSMGbi5VIkDPhN3mrYQlpvexVq1hryQymU7Y9EtvrR3qcBfdFdWX/3a3WMq2Oqll3891"
    b"VrdDqzkywV4iRxpXC/CCaLlQ7IkSDydhHJaxDjNwb6fR/lK/zW/Wdp36b4JhByBnpIJpYoYH507Em6mX+/bqRoNS0Z0EFLoA5Xum/b0CgRFOSSsX"
    b"QN3sAo0oFlSA4LIZxWzYY/gok8Rd2fyAUQBhxFDC5EqwHWpmdhd1fEkfO6Gfs05X0ECK54Yd0AReo2L4vm5eHiDAQd0ArycbB08zGDNfUFdpL+mD"
    b"mEP08yRJ4AOH/MXp7HxYrav0AyRBxVqzI1WwKz8YNYkDNhAB/eO2blrtv9BB0xrZf1vKpmO+SR7vviXxjj1fFFbP6OZW9lv/hoExzsAz5EoK9W4a"
    b"1Qf7+zB4HnEQtTDhB+/Le0frgVqT+EgWyFpAEySH0wJQZe7xpUc3fFjyZGtcEqTzD8y87bDaJAkexZ7YKwRq3gICZvA40Hy09Utzsm31pjfi8FeG"
    b"PpaSledHXRzGSPJNUFMeTiYbyENy/dECW/lFaxG0fk8JxmNIWHwZZGdS7orSHFO3e5A+kU0GITOQty2YYlkvC+9qeQbyHfsZK8BS+NgNbWzX/AMs"
    b"2xCMxngK9w/5hjOGPbPihOI3ZcS5ADp3OCJGGGxmvPzswN72HuEChdZTVQGZcQDj6LSVoNuC2AW100FrYifL/rtBUXA4j8dOOoVfLzAAJi/qRFVH"
    b"Y64MnwT43vAMuIvBJfwppC7Vk5zVaIf5zMRtkvJJUIq0bM9EKCksM/OEnyEwcn1bnmiUpEhOFDtpiBoHluE2HsRYjNVFS3nU4dwTvOc8irOaeEU6"
    b"6WD3HRWONoujxkBww8LGTSVZpO1x66L7TkrmVicj+AhLt/OcfvXf1g/XcLLXHgiox0imdSi19ii9PfWR8R79+Dz6WILZxOBpY1HquG/3s/34PWy7"
    b"Vx3Dv6QhEq+39muw5wJ3s2aqZTXpmIeqtAnXl6qvGxl86rnU7sbbFDydtDDsnm5RVf078IvDNW1mHcKyqjiMD1X7nOcX075v0FFHnMmwkUSkiPI6"
    b"Sz4V2zII++1F2lLnOnvpomk5ZlwgUwbFaci/uX0ZNupU3ZU7mCfA32xGTmI7oTGg33JLVK9uTG3Pm4SWv+6F0Vr1ScxHFP0QKqG330AFbMPPTQzi"
    b"VRSe22Qht4FJc7p9NvfsE2YlkegcaWJwTnbdFnFTVxjHpIweGRHRiPEt3X3fZFiXwvpBkTw5ALfaEj+vNsRlujDvbUlfKDz8JnRn+ORLiLTiTtj6"
    b"rgyTau1P8omI61Bbrh8P3PA7zxuNJlTcuanwYZ0vxYbdsUsPkVu1dn3Vi19iiOHGW+31pBe8qGEgb+5Fj5sTtHKsQfUXmWRduf4Ek720Onab98Kc"
    b"91DPtu3EsShSxiL+vssLXFJIrf2vJujkB+IQEoT5taC/WfEKrakxmGDm0jJM5OOH/I+KCDCXBpjCHNCcdJHWn2T/4JVzs+NPTt4KmsVfi9HBy4o3"
    b"94UXrWU0tAS4M0FJHEY+APXOtk85cbMFvRZG8O01xnXKZJ7dZbn2bwDoaD4m8Tv3+UEkcxyEd4P1oUtABLDp/uoFlFBbWvPk585Kjr/QxoCfBCR2"
    b"AABJwUhNBxVKn8BGwlW/4F38WWnAPboWE4nJOzAn3rSHjIHvwVkMnsNU13jj4fsMl4InLb3Ahcuo0CPs+m9Iz4aubbG5rkHoDCuzis0Vn91+YgJi"
    b"9rOEcSUzFQ3DOgmp3cm7ilwBAvYFDm7BBohjBFFFMK7fUBGtifaefXBAvOGf7KVmoFAOmimWpZn4Vzd7ivckxBmTGpCx1rshC8NRraLTigqnqr49"
    b"zh62h8t+xfnp4djFQUUKe2acHvmoAWGmqbaiuv6XLJUkTkVRVkDry1rwUoTjR0z4GADUy/VBR9xaH7zEVzNuf2wYzH5KcyRRABmpsGj2OtW7xfoS"
    b"B4E6J3yl+TybboKSjdpUMTRHVl5uJPN8Lunu3K98qt92tP0kOz4/Qfnrit1a1KM5WD79erFdsg1p8kKCU9monZ9VBF47xil3xp6T23Hxaps+0xSl"
    b"9gP2YQHsIPx4wGtGXlrJPYdrUFUxYZ7Ioj+J1bJRrnqbGC8IXj8KBWawOvSloXEJjsKtwd7yKOtO3t67uYQAM99T5RjlWVbfcEVPROjZBLzTJUDw"
    b"AjIZjQd9sqTUmjPgtj21/CDviX2KgOaz8janFMbkpRyR8LsXYTKGa7zKS2TjAVJtDQEnyFdw3Ce0cRAa8mBVME/xR/WVkUHjvzkW10XJytmk5XRU"
    b"+i2f0w4IWpa3b/2oUaXxDDZUNsZML+hdAc5wPDdqEoQhJ58ZspCDlK57lO1yewFd/DoOJ3WZrq6Ir4AM3l2x9cxGUxlUFjMzAcTrrsXatqYmWmji"
    b"9UuMNI+/5xgCJ+tjEZEPTxRbztP63zW30UxcJo2sGpL9eYWgPZPU3f1SWfiM7V1Dhf3FN/uz0amvb5GLHcbjq84PLe5g5IFlVarLF4MIb9ZT+iUh"
    b"IR+0vquud1MBd7wmHmDxB0I1EOTn7GD47OPFYvSAZ/bBZ5u3f/qwFiDBnguDFNbXX+mxQM/VQoyzwn4O8/21+/fhmBkeDyFTrDtI7JsqDi7RaAAz"
    b"lkMQLkceCWNaFfEDwPc67ZocdiODxbrZF0/MDMhok+U1VzVtGQZ+WEaxpEDG7IUYHHjSVpdY+EXjsr89CvPPa3I4+Onsb3CkPhEeGyzAs8vd3a94"
    b"c3wnlqhvZ1xkrIkLs89TRbtmtSlTMl6BlVJdfSid3CpJib0GC2rG9W/JuKd20lKvjY2n+n0/zKejRtYOHTfjOUVU7STbeUv7yQo7uAFGcuKvYBen"
    b"pLGSqBwzuTQeKEoJhIQyDTSubshdqDjb6c0froBH51RFcvMu7OmRM3VVYDPK/RE1+OIaya5YXfCmIiFNmmsnsYhjxfywTcBlCI3fG4DStXmWhw2C"
    b"jJ6pnm+EDyKr8FMa5oBhS/H9xMj6gy7ibOvC5SacmSNweNe3X36CSAxA8+sd5urfOJQ1V36Sh3XXT2+bnPpKloq7peI/v4x7ADsBnF9ZdgpwfnvH"
    b"M3sgYR1y6HN3eZrNx2F/CdZem9P755eCAj6iSw90cqV09OQx1s0Ix3GfWmdS4ylHHZRJeEgJQD9O3Qd40JVIc4jD7FQcZ+2uU6kXyRFTYTtZPHwL"
    b"XWGJUbcSrO9/shzfabMrCI0qHlWnXf+9gbvC1qtQm9+ytDYcuBBc5WGQkq7+2QmTPAhxE9nvfd+DHqQ8Vss8XyHSkQIcvu9PeqwxAqbfa98HJEtz"
    b"Mz34/JPAFa19OImb6BmDQpT7+4cw7zDGP4ewRhq9LT6lP5GyVtwwXtTDvM47t+CsWXRY/1I7uLhQIuv8JjB18rtk88cGTEj9PWYB5aYnqXxrM7Mn"
    b"r5aJ3bDEsak8Q3t5+jQ2xREmNQdWA8mDr9vx6y10NmbE56y0j+ZfypBNC6zUgvtpdIN/bFO6aNXx5iJQZgwYRScuXGgDogBfAvZSowzwfZXtg8/M"
    b"FM4S3H6TZPUEB39/XcNqMo1OJt9HVLjxbSagTbxLKKgzX7eoCzbE+iD3DohwXBHhLwo7G3p++MdMm0xWpurDkkoDt3l+Re5A+9/ltV1iMWPitHxy"
    b"bEvQemhczhv5PjdHgY99vP3bTfRA/hp5dQp18UtHFPVwIR7qLZTm364Mamg2Yq1yAwyeGosehMIAxF70meRHjts1TSA54+RQjGSq6GmnldyBdy97"
    b"O6fPxo/7mBFJBZ2JEaCu4kT94YaCWh4nN5103i7lJuM8otu0ukZZfPZNBkH2TNgJx9oDLgsVGcigYkNFsQNdgEHwDH9BwOosk0qt3S69gyzf3bEC"
    b"wsZCjuGbQpmKoU7xaUqkvPVHByy3AIm3yn7S2VreNlF4sLw6zNZcxu+yTo3XK0vrLf2wCLowVw18+2PSVexqlUW35RPnFasXemOW2K51zU1lIKq5"
    b"pphd7d2n9s38cHhJrMsMo2V+jM2ckaLh3jIUiLE3dC2kkaMRBKFQrMz1y63np4sBdSN59JKI6+XoLy5+pwTJjEcCFmaQOr0G5nfOcU8y6dYpot7Z"
    b"lv0nhL9xAbLrTqHJn7xDTA4qtacAt1Fx0pdDFuPbrKQ5BKT+N1ooWhuf1v0ZcmoMJqQ7lcaTw2T3pOiaSteyPn+2iz87EdE+i709y5eeQdhAD1GD"
    b"xq8ODfgvr+P2QYBFyi1fnS+LkY3qgJN+/iYknRdfzN0AyW6qPP4ghctMRtg1XdfbsUScYzE4m/flT6RP0xvvj7ZwnV4Vgo05aKwqGU3Wvwv8PfJL"
    b"F38pg6kdlAc5C/p9AVdbVAh+3v9EsvVUPobVCvOdAk6iLyDCkUzaXF/6rMG5nUakodHsF53AMa7zxsE2sC69IiLq4pU5fLVM4Tujq5W/W2TNnBfU"
    b"Fh98BRkThUSqAaCaQsm+JVZXazvHDsCqmIjHeBYsEVsONUBdmV8/41VlDiDHEDwwfzhLU98GaDuImQ/tOhxvUNx76JrCj/uudOXk+AJNG+VL8jjk"
    b"fJdc6ZyqkEHuVHz0Ra5/en3YTQ9rkTKgvXH4k4qAv7XjXmeLbGw1+jlh3I4Tu8O4z0ON35WN1/gXU96D4DplQbyG2+pADzJc3cvctr2DE5Rs9qu/"
    b"2L53fOUtCBldnnZ0kmwDlIj2L9ISPmOJAymoVjGI/eUiWL3C/bfLt49tJM+X+fliaDHL5zXQzzSMw2tKPqjrs4y53cS1MtT7qjDf8rzIlc+a00Uk"
    b"xvelvHL/GIY/NbfnLgCh/M63UPXekk8K+xVmbAH9r1zR4mAXKmU/4UkmyirWu2I4fky5Db5/EIWOgb9PgGwy68cXzw0ytA2WFyk3r1FEP4TB/Mby"
    b"7kn6hzvzVloMlK3Wj8PTkTZV+iTUsVwZJ67A7rOzKxxXpE1kDj7Hp5OU52ofnx8f9eD6XbLHRDeyKPdiqB64NwxWg+SguJl8tk3NFJkt5uyLTaw5"
    b"U2zLxXfEKCY0K799Ar8cEfrz3I9AK40Nn/NLVTEWt3C/oPEAMk9jpgj4cVky5hgcvN29OR+/SeobnmeObrRPHmRaQl/Nr0zjSWftnUMWaI4IxBkK"
    b"Shf6UGZwyUnYrfRciOOWbbZPlusGsxC+cGctw2L7nAR3+2a93NU73XbpN/Ca6jz4gFIbr/zBbG3J74+l7/bHojDmxco+T0iDCO9pCDY+XA3V38CD"
    b"WjaKsLCQTL7AAIyJBNJkh1Om4gzwwUKiaB7q1eZ9f38zrXSrBpPTUtIRw4d+rxSOWNwqVGPIBaBt964xkZ4RECePp2ddcs5wUY7eFM4i+9O6SXh6"
    b"elIMwP1d5kMU65g++McXqzk4tESPTStg2Y6DVTGq2xgnRNvicdsGn2eE6moom57rz6DMZ3emWdHXUiaoZenH4uTSKBhi9Liq1DWNqnMKe5nfEsqz"
    b"IR3+M8ueBqODzku42DbtxGemVEPQHiFl+Py4LzoHCYodlEvjRsDo41lgh9yKDX7A0r77Ck0E1GsUKW8KBXXMJIO0XWPH07WxnnJfuKBN79svPWjc"
    b"w/g9FkvMRH9tqv4OrW6nAKLiYGHJLboQTpRksxx9lsWyKmzZ8fTGOPrsLY1pXMiNjpqN3claP/4jxRhZiwJEqAbubB+6wB700TZZngQG0j5a+DFV"
    b"sIMzcqenGJzX9duD3m0hAB0UmGUT4/kZQejDgelCUmSJCugYwHDPnASmaY8LZUPAc6VSgUYHvnAqBPCEMj96rZolBjYak6F7PS5rz+Icydx3IbWb"
    b"zEfD8/pmgnvGFD0fQ6kVfNeLRfcCKKmhjtuHKixkvsD0PM2BZbaNVET61gj0XVydEfCCXZ205V4iYjWcjjQ6XGvdOyPyCTz25fpiFLYPhq/Px1kI"
    b"MnhhyscSySCl7dZJDkaw6sbt3gp3iPDXckbI+IIJM7tHZPTqmsTwy8D3+5IvN2AbyPlMUUNRHJ7PCRb2Gbxayl8OYh3McSsmcn6Tr4HjDZMlU/CG"
    b"nsBsfmY3bY+HQuVwP0lLkij5sjkydB4YOON1vnR8KO/7eYDWSkK7dI/32vnFGfOMUf5W9FKS68Ww5oYlVtjOg6DtJUnDyJ33PvKKnDu3C0eprm07"
    b"LBCWxdI6mlSM/3zq2w5SsdYP7KidTiqgAq22Okt4YPHrAIBqFeHf1Hb4Al53Q9ndFY1O4tr+7k1eb9hxGJ4NdKO5vXid6CAqIk59uqoLIitHzZyU"
    b"yOeDmi9V/oYljqNF/8J7wXBBeBirJ9Bxwz/JzkIls2m8HIl3x7W82WDpsFfgKvOb1D8s2BzNJMBtSpiX2M5s1O1k34Dhi9H7UIzkD2Eu4dm5OL7V"
    b"tBYj+jpPm/P8k1HVYagdVieOtGXGkw7t9FF/375VRTCzClrVkICTjr1xpSxdyyZyXQ0pMWB3THozIeTxpArmNsX77NBzs5TZwqEVkj1791pjPjaR"
    b"lm7HgFkEbEHmrAJbRJSC8hEz7aozf7v0FVO6f10ZuOfJHYdPeNW3CJQWyxNwrtBaiNkYajUVCFxMHsg0jxb6FK6fInx20f7UkbS8ZkWmjHRRUvTd"
    b"zkA1gkFCP8wpOEzR2FFOKaNjAOGzipKeLWj5nZxuMYRNxbqH6Un/CfFJSJ72qUx8hZi6nCEXkVbzoyWq1ZnCcMyFpygGuPg64I59GfYR8Plt7mfE"
    b"/qHoPBYdAqIA+kEWelsieu9lp3eii69/3j4SzC3nZJhJNb9wQFgpr5h+1rcqhHm27/rTMhX6HTHgFjC3pL/9eX5SnKrq3Jwds8ENxnWEFOkOxgye"
    b"ny+hKUp3ed+Q/EN8PgfuRyL4k72qS6YWcrIsP5EPGugKVBJ8vm0NVOSgt7YEvcuLCk7799YsLYcR4jWrDdwvKtUZXpkAAopKy2rGp69wlalqGeQW"
    b"VCsdhPEdZOTQ9cVMNjzQoRn0mU2MIYkHMwi1rzQ+nRYVMHzFL0iNe5bulet/uQKqCJkRWpAADZEXF9GPs62tYy3jgLKAsZ1nEv1uuXBSsvPKPQqA"
    b"TfRMth0OpCKH8mjIvdQuFrLtcWbF8eSnbFqY6ceAJMQaHu9oVvGa99xdQ3PuH8ul96Vv0vP62TL4BS73Afaviq3SG8SlJJFa+qzniuZ0/Iijn+Sl"
    b"FznEBFxVagvnpokC/3kuiDMtq5J8nQJoyPwOfdkE0R4nxd7aXLntmKTR0JRNFYCmFrYQwN74unFhIIR32NzdReDGJNjRgLr7KE3BL/jj7LdOViwD"
    b"EQlcqK9E4ltuM5Z+FtcsdLXPX9xcC2CIwVlwBIVS1HQjiUashJAU/b5pWBhvbsPMODlrDu2qEqPi8UQxby1Pg35GdL+S2RvGJJKk+IsMGP+NgXiD"
    b"lXU3xeYT+rQmMVL7dSMYiFAW02EgDK7bguBhhAKrag5m40TXySJrXYCWPhHixGdGDsywfXtbeEkcjEYM+DPFQl9c6EPBS9rsQxrST2T74+QPzXsx"
    b"mVo2D2tug50On8P1vpw10EvI5eDPuXgHrXnIQ2txrGt3UgeA4KX/CSJKnj09EPxqEiIyDJGkA2N/XOjfJP2O78cCRalIQJn/QDHr9xn1s0YLUe6S"
    b"CMD9UBax69z9f6OBMOtYvgWHdLpjjn4ozfN+vC2pBrs4++l5QWBd6r6kIqs50KdO2p55C7Pz8326Os/gMszxhccd4FJPF/bU9D/DLIVSSTDJeiVl"
    b"aJS0SHx0WwAVVkW/WuU8UBqgmBicMNe4Z4r3EjGZTCqAFlXBSaWasXaR9TRD15RkwnDpmxq/6SDKvTI8k3xgIgl8ObjWOV4ZJykrDZnfN8F8McVx"
    b"0pVK7BbboC5v0S91znWatjssmU2nfIHn1lQtvbiPHfw/M7HrtUPosVPVk46u7mJDXYT3VyiklJ7VIJ/wyedq6oRfzJAADxg5Fbcv5AWbgZ6szsfB"
    b"1r5GLupNg4Z3nIBlQomimzyEi1U3ZsG37ib0EiyayRku4riViGSYWFggGDyCbFsXK2iWP8j5ZJGpCaPYzYvac9wF75rpay0PuJ9+HAzf2+vpJ7PU"
    b"myT8PJ69gQHmfiqoHXyHvXYtWMy0wNVKjrUE0bE5eKsjwFMu2QAVUfadT/YmXaoLzjFu5tUtJ0t7hZfS2/OKUwqjWOsmkk7pP0FvOozxIf1rX8VW"
    b"16JNTj+2i9cZstYHdQkTgJH/11M+XTR7r9fCbf/7hDe52/Jjz2dd6aF4O1WSdwSGXzUATWqrbrr225P7HY1PhA5l+yrtz8bYbW7IpGyzQvKhEOZg"
    b"AG45t2oamPsmsbGJzQ7UCAwfptzLKu+mRBAU8ESYlTWIZ+HFH1pEuGmmVLHjUsg2S5IOQ8hTYsbp2BBruTVnPl64SZgy0PJxJ8jXnsMejx3Hq/vL"
    b"vuBPytyQPJjwSlQNaFCOXBrDQ/FQ8kb/5wjcQ48PTKNJvfklH1UqI0GJjhFwBm7r14R7E97LlpHwlwYMMBiUho/AGbbfYE7JQe+FlbxSH8BVi1NG"
    b"GCbxi0azT7OjH7QfLYX9J249zUkCNKyoQp/IsS3w+VMavXQ6dvSQMVv97upVlL7Yq7oiJs7gRz6BVb3egVMXjfNU7uDbeGv/Yut6qT1fpLMLkPKT"
    b"p/3eUztBoe08miNK5xKdipOXEPsAEmaBvWyKwybOQBNK2OBbknp9+wB84/liQF2guhHKVOe7VCuwqlWod6f8ij0y+5zFRhzdCOgxUUrLVUUVVYIb"
    b"DlahVpYrWVAq8qVwtI/83fgljlv0aBRQXr0jknAQmUVLU7DZ7T50FzMVuW3N7b3L53x8EChxW4ldv2xiYg3ObokTC0NQqLUS0igyz45GXuRIxh+S"
    b"eH7/q178KnC0xMGJ5d0XW6uSi6A8xgYNazU9JfEzQOO3xaCgeCX7oBAeJNiiImIUnFDHsO1tbuVTMCeZJFIZtl6ifVLBSIa07IW24UXSEQ7Uxrl8"
    b"w7xgjAd30mh6RL97vYajl8G7klXHmTmTqB+LQJbEE9GiT698gQY5uDkVjFl0ngGLtQslzkuE0VRYHbUtlqJx0UbcrcR0nf/vT9EOldRlPxUGeYRL"
    b"EtlNlEVfAQGbNy8yFnrQDFX6wBQf0YKSxV9pDkKonQm/k9c2kScHwHNoSmXuslXbV2ae43spVbmAt6CeJZ+PpXMUsj7ZY7KGFBlJ2dOEsye4sJpI"
    b"b6wCYouIYyUK3YP514D348hhItyBXweGpKTWo9xsChvjwumHb8zSwlcP8TsEVQX7vvAIyNRvt3+QI0xjGM5bAc/lrvwQi0fpeXPSLYXc1U63z3C8"
    b"VQxbJuJbw0OzDlPI7YVLINpqlgsI11bQENexhMiCffJgfMxUAzp6IQYuC9Tg/eBdrIAJezw4dyZ2G/hqTuwBuF6AO6PFfTcx36Iqi+994AlUf/b+"
    b"yb7gs651JwAR7x2kGhXtgJaD8xDNrozAWMbZOFoQAsAospLdECIqan2q1FRsbOxOwhQwqCcLJMvg+hwHIDnxDdzK32+b0jQ9vBU2MZ4mFAz32sGk"
    b"fXLwJtpA1RzCoWdSQjM8cgJH4WdATZkipYmj0wweq5Ck46baLJFoGi5Imxq2atue55lR/VjO7URlIkgpQOz+3znt+p3dg9OHe5CgMUQH+4B5GUgv"
    b"w4iMjFOyjLm80UCyP2tbqR+/jvG4RzQ7p2W6zbmbzw/m7fTX2Xbn2/33mn89BriFwvfp5uSG7ucfQq+/fQGT8kb3MRIUnGOVff2GwcP5zxXkSIJP"
    b"2+ErCd3bPmmZqGWlO7iQ6RZxtgdyo0R3V7x9QMZwmWtuDrWOjwbDrC8DUx/+MjRmu/zSTn71FbLyJu2Xdl1cjsnCtda4Co7Dl3SD2BS0OtEDSweU"
    b"8ME7qS0e7Vs8bLDhlwbrOcGXQ3q80NJwmr/IAZ+1ib+bjlsnUAvA/VdCmuOZdm1EyvB/wdkIQc+U9rKoKuo3S0EiAkMbtArvI9x8H/Jy21rvb8nz"
    b"ZdN1LbFMyXF1K8nCB2LF+7UsBEdmLW7uW6oEEHEk2RRtJW9WXBBD4VoEaFHPWdZs9XReAsgIppo/AEdbZCSrNZ9erCTbDMvKTM0aq7+Eq1W/jMIu"
    b"SibR1moGs61CItDIqtsQN2Yd/zvLys39+6FXZp0NioMf0ffdrdcBlgcyoRprbCkfu+dE8E6pC+lvxlESpWnC5jGYlWb6sOEGHpDeesvp36AkNHv1"
    b"eXke5p10XgC6erGM2f5RZNVaV3dER/73CxUD8GX6qYg19rIAk/jG3FT2cn3+DaXtDn+yrE2+iQ6J1fq/G2tslkmzhuZ3huaEmpGVevb5t0H4jL1x"
    b"4y/CmA87Pe4PbLQP6Zhn/Djh7YGxhic7rLVMgryDYcPl2Gcj6tRVVldADqBLYdyekpBpRGa0+F7NijPCdHIOx2MVcPn/y94RNDuv9PNcF3PQ+vmh"
    b"lT1RK8tTf4fR2WFRf/ZbNSmriUt6AUs/3rb/va07qEW8D4iWwAG16cd4bNegh2JwvlyZR6DXM0obPF9nSZqVsl0wvwt1Rif8+1ioRjU/3BKkSM7k"
    b"8nc28GWJ5VrBQR3snbW+5gNjyZrW+Mqx7E23CGtxhtGvv5mRpJPMPCCIBSKokYgmyiLmR/XhQjJd9jCRuCKAU3vlAJlJu4zbIdM01hketSAskdpm"
    b"ErHwEZy3qnccCjb6gcpsT+FYpkA9dBl9KHHfv37ztvKcZ5/KoRA1LQ9Ia6GViqvPiUojWTNV40zcM+pgpGADCfM6CZHCINfbEUm/OrhSvmB0MRkP"
    b"MavNpiqGdrPlYod+6cr0mo0/qRM7fjtK1KWC8TvmHyLPQV1UA6SardX/UiXXVHWpq8VFj7WZa9JHLCM9f0KCQVtqVAwl3V/VGMLW+bS4ltw9BaWF"
    b"trRVtlnDqZLngPXNWIQ/cVlXlMslMN7RughtFvaHo92gydVdzMb9bp5DjI4AgiRa5jMxJDOAZYeSL89LpWI8brSNBsk37aogErw/TQHgOPHEd47o"
    b"8E5eN+SLo8jvixYgnUsa5+5bIVuOLI8eFp2UAxJUfN49xRdMfFJJf9YGKVlGjBcGM/E0077aI9D9sSovso2KCasHpNSkIrWtasgY+NYDVEG0P43T"
    b"VzAxqeqc0C0hrXYsw8N0IegIRLUI5b696lq6NkNbNu7G8gS/Q7CGsgJRWymZ7G7P5iElqQ9dvBfzvFrkDTMFYWCTu9TVNMVvWkpbxgSgeVOGs6qR"
    b"YMvsh7Gd+hLFZgvwIUQP3q2F94DYuL4NH/igJ+y7NHFxSPnQht3mIlCfTXcrWk3ms+e+1Q7bgaDzKUTu+LxHaOQuXOxw0TGBlCh8HzRdOZ6dUPQ8"
    b"e5r8Of3voi1DqDJI8m3S8bl7T6s9YUG1XdRqKstuYFlT7bwjQ/0mNrud0uyT6sE56OGI8c3vIuhzv7v8csSev4wM8+/QFmTTbZ/aBRP8G1EH7vG0"
    b"V50MaW6VcDkBA/Zn//XBtrvICT3J6STBimY3gDMFiwGbsLXOM84/rniy3tVzSg7ctkl3gPtYBuUfBl7IMvVhtlgxldwfTdfWev/yWPZbqOqOwPMK"
    b"zAkDo7hZi/DvKynU7RJbAF5u/2IM5U2CBXKYPG+rEBR1VBrBQmu8FsCGhVAfFrL1JmM9SXMCcRy1lffA5K4YpZI2PV/fIEqE7aN67tFsW4zup3p1"
    b"5peLN2Ro4pdlZE5GkmxzDljHGlTrcdQ0BG7xwJ3HxljJ3fVmWG4p5LzY0OYjSG7tXY87r9HJkY92IKDFEuil82ErBy+AAxn9WZ+3adpfODTgFfqN"
    b"MzYCVt7kUsaXNzBQKtZwY7ugQPy1bG99TOskAfE3sphW8HyL8BqRLb+tVZnKUeqec9tqngRybqnm3Hds3Lrxp9c4FVRz6jRHPRdCNzPmMCLil21+"
    b"XMoyTdnNBnPXbyt7apq2cP6wAxtOV3fTouLblXD3Udrw4IWonWSUVXUlsNu4dJTTtAyr5tiEcC7puTP2HUyF8nhrgIKZCngGcaqG6HlFAIFBq0nv"
    b"6+tu3mme8VrOXZINqAh7jjtSCihNr799mTPleYkTQURk0OxzxOM0uC+lLfjGL+TH47CUXbNmP7u8/M9e7ewcg2t3VMVXb9xS5bhBO+t8Pr9m3ZNl"
    b"x7qaG43rAA5LkJndo+O27QyfHkqi9QQhkpNvOSEPAgDxffqJ1Bdqg0iryr7tvpgTj0fmb6dK8L3nc3n0T8uZ/mp8O3sfkWvg+1rI7RBsC/aD3Xfo"
    b"TXNdGmnRJJPlB0xmj5kGI2XY30ikUm91+lbJvf51e5kSzuoQYhYd79ykvbQAPzF0kVfb5lr3loUDT2TthHRGQ+5GpksOsAbsKMjEAgLE/OpSGlP9"
    b"NfesFBXRQkTIKosmdwS4L/SyoeuDlQeH0myggTAN3DUvMU55tZ1rLjV7tx6/ZqJBilbFWyuyDXv8yQ8IXxleezmwvfk5T9VCPMZ0ep1/lB7FfSsj"
    b"0KNcPt94vpvzQ3QT13zNnfxaflJrQcLFd2hteASyZWSg+BwkGkYp40jC2f9rT7FhZaNjzHbINb9eThlTEjLKfVr3lQbQrwEr3KKRZaf5SnVwkjHs"
    b"8m3OFfBh/eqACrzfapkRQIpx7NjVGwlcsDkOC3tNmltIkDQcQKmOMTK6gJ60cT34dHyrjfr5xoCBuR1+JEDqC/HTCpuDfOLaOMrg9R0mxHWbC0EX"
    b"6DOGKmM6Voig++W+m9wByEKZYICivkU0IGvtQNavm+JaL67GTcMlE4CkF5vDIa4wQaAxn+VFBH4ES9yCVS46YZ6N5FUaK8BvokdJsBAkxmUgoU2S"
    b"0OYgsWfsy9M45GT3ff9u7G4sty/2EXAbwf375N3w4NkTY/ihx4yrdv3bRhBGbtGl2kkpofpfLi3J9eomp992Zw27QbT0krXA6YUFs4zycKtCm44o"
    b"0oGr2X8+qZjurfWW5r5lkXhl/kfSFmPI4kzI0M1KzLPlnrPmU3+AGoTfLrAdc0NQrDtvEBZ90PYQDI++sBR8UgggfWGKHvKRax9wtvyLGj3JMVlb"
    b"tGiW8Cf7ku0KBidlOpyRukSMxHnI+zzR3vFmUPE1216DpzZQTGJ+8HfwnYP3xj6d8hEHNplP5nuFgFZgOryxNnKqR2HQN15P4PcLLnme0bjt0qja"
    b"CgeityAearsZQQk3Z2vl2qlRdScVQd/FEJTaJC9xSEtGjABeDlMoWgXutgUpeWRykZwB/tVRpCKJFimi3/Ngwst7cqjByw7ExbhpM9tcPae57DzJ"
    b"/WwsMZE2RG7uV8IPr4UwK1WzA/SiWQxVrQcQTO6FAMV0o0VQ3KiHS1TQ8O1DAMCFgMCKLyRa5susaf5TXMJPxc1jSjOWDLiW4Ul8dCO9nlkqtp0O"
    b"7U2DPPIaR+z+Tn1mkjO7a7N2ty4nG6kWL9/MfGULdfTV69vdHd1+1NcYnY6ixltft9sDecJnV02ldaLGMA4tgpuTvCoccbLz+KKofA38YlDDyyFf"
    b"ywnHRPRv+pnOxxOqNLFl/dX42dKdt82ESXgUcAb/eH5lVZE2fUziUM/Nz48evqXolTTJGPe8JJmlD/eBvns+8nO3AhnG1Y55RGZ1+GaRvipeLjMy"
    b"tHppxRvfCEt+2LLCtwiw8jlkjIKh382LTuIpEfAGy0Y1mKmihlleq2mtme5rB6wlFd8Vrl5rX2b5Q9g9LLKZ7zwTgaTKIVajWpm1QSS6If96TSHR"
    b"EGgQYbLabcHyXmwYy1QqIJ2Qbio1EQDlRNOhQF2McCo8v0sbO+9lZIaFpahr2fhwK4987sjRDYLbsy6w/KocgvpFMJn4VDaONM9BZXQnA5b6EOZx"
    b"++AVmyqaNbwes1JFm9QEMOXtbxh6tGg6OPnxFoAYRUP1W6tALeU/CxQYiIEgR88IsnBtBjpN4gwtWZuNhTnt/eNCI6rDxjdlCt8mMAu12QYGqWeU"
    b"HnUINFJ/NXyfwcf2OIJfIhA7LoIV2vKgy0kr68OF2Nv8gg29Us5oIetbhljHRa4y1P6XXDs0Y94CKtryYSXu4hAQjBR4L30zFB60p82+x6qgz2mg"
    b"oEYKx8TpzDG3rBZfXDZOkQiNwVuyJzSipyJyEMWD3kBOxamQw4L6AGdqCSBtq7lZGZIyQgqpSBJwDGr2QKcwLWiDlMir3euiffXyoaJIyuzrZ7P6"
    b"m4Dozs/iLfwvKTtrv1a0NUA1oLO9gAlSulJlpQ+skjHpGKBRWmlmJPPHjN/WwS+natR90dQjgGabEAWbKBTkuUliHQD25q4JwdZe8BX6FxMMYrcC"
    b"hvEZUHs6wdrZ+lR6jyQqx828tfx2wleBS1R1XBlfMwymDWRGwkMb1ghtgVGkGK2mv6fb8r8NarrOT/ZwkIg9LFh6AO/VCpovyNfmpofLF2TkJxe/"
    b"SuhqViv3OJJUbdZvsWafnTEr7brkYxRZlfS1Fjz+/sT2e0Ya91VYPe0QF+3C7/e9UqWfPWKja40gwd+0Vp0QfGXZkn5+p/LzfBDUBzM54UoaiXmp"
    b"lxU5ry1bZUxMcOkyPISSj3TawtdReK42z5+5fXJq/aqk6fLr7/ebFbl8z5pypCCdycDUBvJBJkjX27rrTbhl+gsXAnEG3TQOfyPY07sw/YbJDSc7"
    b"dThbVG5OemDWQlMfruFqkV1UJfHBV0hujsRN8rVz7TgvYHQOeCVztzTro4JNhpzpIW64XBCD3EGQ8Jz7VTvcAuDic22aurfPY6TH0KxNJ8byB8Sv"
    b"4YW/RcAmzLMPCiRcMu0tX/ydY1TRgDrNSigiIjunDAQ/5xa/t0Px0H0Wm8auWFlIxBPQ8sB1XQ4Y+cTJY9BDT24OR7ibxWB08znteEpvMCYfYFU7"
    b"TMgmRqCOWZ1K9IRQuzoAEeL5IkiNrJpRfrxUjeCBqd52ktd8gvj61AbeDB3+hVuVmotE6Ujd+q3UInyM+j+3U0vvQAyDMVesoXtJRaq9eSv0j1jw"
    b"ixgSsL1338qdkV8kmL1zVbvBi3J8FdOu+y5Mf7I8G0xXR4ksJtLJEiIyAAxfGEa/WnBLdj/TB53lVXRkIt8psfzAzwzehcE6Zzhgd+gbJVQZpAvv"
    b"35ERcRTRPmeJ8WYwjFbx2L/eg2HfpehUhlkqicI3AfIPw1Ztrr/nZdi0g7o3EcNyw7/skrRV33y5zdxde+cTyrLaQ4yVb9CRQADy+lm7eFvrPk1D"
    b"nVk1tjtkQpFzaTzJQzyQvIAipqs31L291nZlOQ/bqkXp4FFoh96oS0IYbobir1ERDHOYjKkCr6KlSZpZAOzLH7RulHYjv4Bi6zFihplVsfSPxCl2"
    b"pOZchhU0bm6kZ83uQl+3cgTmLYtzfnsUiq9RIi95pi+JJvowHP26pbRe94JPUSQoZMes5DcyKCj9vt1DEp8jZq8oj1RplabyGIYYeL4pNPRmtWbK"
    b"T2AxR2dI10c93fysmnmJoBBHIoH8P4kdQ4UCaFzx9GU0ViviUJcnvMlOaVk5rz+KcPIvGHL9HSo6Lch9VBxcCn/dK4oa7OQWFtGHcJQL8WpmbzsV"
    b"RDF8na1FEM2N37bNEqwGjttX4CMIcA9q5hE+bKbMqICbUyll0bnZ0EsZ++3uLvl1NClMycALev6HnMiOTG//368IfH6FWt170i/fGamzTvkSMgvf"
    b"8lz96o7gTXLSeoQHU+2eqalGzB3pPzmefh7JPPhPUNjzhPDAfDMBPUicJ9qqjn1MuBwfuKS+N2EzSccjAVNvQgfChQHL6JN27e9jVnMbab/YdCh5"
    b"rMNp50+zfyZM/R5xkO+uFYXNZLP5URLcXQgXPpzF4N+y0NW7xYZ1KOMjK46exTPkVyfcuOzig6sTzrUA+T2iXnKkHnlo4Uv2e57KJxPR7ZYiC5Eo"
    b"MbgdfwIhQ4D4b3YZ10sQ2VIyZ1yKaWhYtr8PWHw8RheWp7XNRyTndeR5w63sxv6Jjj2DEgkSpTtL4Zdb4a9DurfgmJXOcqFXx9+Ne3VvUXcE17xx"
    b"Kr5fEctNbnI9LH8rd3gQfRdwJggGMXt6SfDwF6eUpmblQg/XxlNIY1Sc+6D/esXTEmrG/mfKi4XuZvlyed8nYJNjZbB+5mFi7A9+8mdLfGHdyrgJ"
    b"Z1Dtt5VsZgcXS/sTuxOWSS1vxq8xXu+K6Xw8ARE6xCkgDlni95ApDtqYB8lMsgTVodf/CVCSVbsPJKUwB55mOr64P8IIC7EacSzEt4chzwx/fUmF"
    b"aORhGEfPk5H45kAFP1Dnp5dZSH+ld+IsPx8ROAA8fjZ+fD7UJx0WJdbGuBdDx1899vvh/CBEbuIIDPR5jujSwMzFkOgyF1jIm5K0/h/xn7dHjgSz"
    b"LK9IpSDN/i1YYk+wk63D7/mR18wVvfD1NtQZad5X4rG6rZ3PBZjq8iZMEkjWHojB0yFFNi9z8U0oi53SOIF2MqXOxrtBpMNHcEnkXqV/RS/cVBZD"
    b"HK//+jaCf5/fKbGhZW+cQhagH5jCI0yv6IbFZnUYSujXFqGHex8IyCT5TN5XfCU57fsryTcJIC9VrEStH90B5ebUhopOkEstuWxatd/NGivGehoh"
    b"iRy8CDkfPXEEZSV0vKoo03KF1CkFd360BndbtZ15booN3n3B45tnODsp+lCFW1HCKe5EOaaON/+8cAiJ6MRRB6YzcFeGceOnesPLrsWVojoDu9Ba"
    b"t4qXNZet04L7C2TASyoJ3RwbkCCv+SK3PnCA6w2YGIIC/noABv5BCEOI/RF2F5y2rC7r52TVXsL376fLZe8qZMHECr5dqvYljnI6fvVTJEXFK8tC"
    b"bYGrZ58WWvOkqXO/GbOtq5zOSogpMcr9mhoYOWN0LtZ4TGGIWmOOBYxo/y1iY8ezcQyKkTn7Zqkh4qaoSmRC6kFrv5Rv05w/TmjpWxWxyZuPO2cT"
    b"6vPTTaMlSWJb3GU8JP1bfYm6P19ih5bGHztV7B8VAyCZNXKauFOaW9Gyg73cmKMOmTrPrYTzQRw+YYJwRiyk/jQiK7Yd5kGf8PDUxEkukjhN1Na1"
    b"hKlxiu9+LnDlrMSMriVToQEbKXqrqJRyQFXZ7rhkqdTb3kf9tT5hGUwSfN94iGvM7wdAeC1OqD9LRZcxg8ieO80BOZ7pQxmcjSfYxrNY/lTq1IyH"
    b"ApQ/9hNjpsV0w1GwLCCc3aCEKgnP7OlChrQR4DinPJ7Tt56wZNkD56j6/vUlt1SOm7gKvJ/Z3j4ao73NjIo5mUiONj0WKkaZTdTv88HSDgJ+HJy9"
    b"xF/vm8hVxiGBkGkhRZs0JtcddGzQ2PJYx2ZrJDd5aMsox7lCUWI9lZFTEuDZ6c8Zjfo8Y3rKKEUfaTfVFXdvoLDSzkDYP3aQ5eqcNAQe5WMRqqui"
    b"FJEWk8qWBfWaO5N6S+LmSpqanzb6AzoPjqWOrvWQrB+TSO1pp8iOjCMWIXEE+3YsG4kwM2e89CGeu/HL5jSiNNNwf/uazcIyRj8H0ptP2si02XWl"
    b"df183B48GMW7yleo7xByZu3/T4MxRdPNJ27/cWIEpbsz9syZfUf6k1dlVTN39WHNtf1FGFZLXa5t7sChXx7tlRa+fkSQphKY6RCDXqsebteUL3n1"
    b"1uBWD2J+avDpqvZD1/UdAosD3A8r3Y8lpQyiY2kuVJAhc/RUxPTlmc2qHg1F81xvMpsBB045L9RhF2xK5gHvGfqUaEV2i4WHt1st1Eat2YufUlfV"
    b"D8KCefG6zyWFGu3dyukKXiDkwgd4iogg9VOlpRqshNX+JMr9DQns0KisiE2IGfkd0NuO+CHKFa4AqNXLPdhzI/hicABXkJ95LOlcQyB2/MbX24Uu"
    b"9nfYL8PHlFTODR/tzrChGF1uzdiwfDPQdzZn7Ns9SKv2RVap1E5Jwj7ZoUb2CPATgxR2H2GhdH7PueCtCdTLQP59VOIZjqkqzryeA9Tva1zvmMre"
    b"qjVIfFMMBk3QN8YPySqSvesCwf7s0+/C8hYq7TeS66ZiAZT4Vp7iBJ1IxcWHcHyEtdRNt7Bmvl/bZ2P2hqTbPgKKOR5tAfbpFWnvp70dAGjSLQ3g"
    b"0bL3Jz3KjxUSMKmz1ptA2FmQIQD+vNdPd/l6+p9KBJTZsjHIYXH9+c5dt/9Wm6IV0p2z5eghAhdwroV2wayRdsV++rTl3kWtQ2BeAcpCUL87bg1Z"
    b"ommk68lh3BnDWlOVcmDzgXFvmiZRpfwL1iJ+Hov8li9Gxpeo4gUtecFjRR3guglKEvmm3OU6nYM/9o8EBjOFA3dr5XQep6EVyUwVpCFLrewCkYSo"
    b"00vkQvuwhhJp8Hm35pM2SGZiy5zLq9aID7d45pM82eCHnt5Tjccu5km+dyM6mErmC0vK7q3YmxX4lOGtVpsCDX2cTi6sCKD8uq+rsdXga2uc7EjK"
    b"9LM+AlzzxaPSCuWbzTR94InD03FLKGDfOXgjbLGV0reD6Y5R6qBA9umWda5BvEw4tWwJxOUKwxoVCaXjGvQKPsg61Hy/OotMLHZ7/IxC+BxBLsxW"
    b"wAPJLytvl4zGzo15FQ+BfWPQ0ybSZ0DRJZoqI+hReG+N+G5HgBigPPIKZRXCRxZ7nlvP3153kmZyj9c2jWtk2S/FW0lTFhjd7aXAiAT7QZlKhDoK"
    b"7H2IowqrWCQ7CZnJAbkknbzWTvV+KmDR+YBLx9wb+nlWy2BUQ7p67kI99lGWIHLPqE6JiAo+E09K1ZXwOvU9FkbbsPtTUc8sgrqSRfWnx11en2hD"
    b"xY37MAR41qSeWyb6G7UgNsQ34gwummw0KaLeQvl3OuvQ5yzMtMD57KHh90sDQQABTO2+pLKEQEaF5Cy0xdy+VdUIGDv5laXL/4QtWn6hW0oCbnyn"
    b"/nGxzXidicwbsSlxAn0qmPyfZ18aK6FrvyX81NejlitXyWu/jCwQoGS15OT3aZ83rWxA3672Gx2YboIvaRwDlP13PkktfhGC6mh+1Q7AK3xDejZ/"
    b"ZL9sii6cNUbq6I7J68G9OgIic9WLg5CvNq+6h3m8EPob79+j9QSVecZ2FymiwXBLvooaxcITyyDzavGj8oUiqpvT00UsOHFvJCeBdMJjGd8G1jZ/"
    b"Oern9telyMJwU1GvPV2Zfibo15Jlx16amDuaLFIoJWMf+4OO6Z2R4Y8QqQyEtJollz2mDEnx1XWfclMF0HOoXcgz6/WMNjiynxfbrgYmeeRP1u/p"
    b"6HdRZ2badSwc2G+87MS9lJBs/KJq2wmdt+s73LexAtaAEaPy55QRzZROEvfnrJ7O9OjDZVB5UySg1aJUPj8kacaCtRu8ikWryYzdOOPNn5jld50l"
    b"SzozpNq5xHtqIjfXuMept2ALN20/fMcPhl+41pf6TKDbTt78RGWS9vzE25/R46DccYfp62rnkDcETD1c98srWn1OvT1XTOKSaHUHyUF1phOrJvu1"
    b"/NUyDH1IwOC936pdaBIFDBm8xaV6dOZuA+wVyw+VNaDNK6x1vRwDENglkuFIuhu22Fxu66trOsJsiB4N78neN5zTgAzdI0z8sJrv4oeJZ3Nin8nF"
    b"w9MPmyGIBu7vHj3fZgLPBTzUVZvrJnGARAHRTwV0FTMQGqV3tAwyJGYc9Vti1rLzU+i10xhDBQoCRdAo79WzqrXZuVD7DZsrGLT3PxdjKHbV5hxu"
    b"YTyw8EVrdWksipNMZglKQwY1qZLry0vtRoVd+wmRUjj6q3wzwqNS8CHP52xMkwXe3PNpowfuA6+0m9UkRuHwMpLom0h8jU+GGoptaTVS6D2Y0kso"
    b"T41s5/ZkBPIv3ztcMCMaQC7ZcWIm7n1o8HZwHuwxcp7YkKSEqsSqeNDm6cxpafr/cwaD6TNKHREARfFgtPpJ88hUaWj9gfTUvJ2x+/QRGFRqujom"
    b"f2YEUNQKKs73ZcGPlNjEGhevweAYXpOczFngjfCjdT2TNq+8M7O64judT7NhbrxuIQxCFBybCCnFaR0BPYJfRbGUML1U62xxhiEBtuZlCIc2Nv7I"
    b"jQZDDn8V9HpdeByVGSQ4b3WxcWKrXI4hJZyZqtXRlCyLQZ/8SaQGYdlJ2/Wqm/nhS4BepJkuytne6jBpKDy4CX11aQkt8YpLOl32RFIYsMyIsGEZ"
    b"zgrnt2lWuDgg74hrrTvx+vcKFLc/Lx8VYQh8MD8lnwjaEx516J3ql+o/X6d1a8p24N0dAOOEbeVmdhZW3dorx7rPDC6dflr6wySW1af/lXvsmcjW"
    b"HdpL3Y+nE0s04DYVpPb+l8YusxyulapUWFnZYK5u/FqWF/GiEdB118g0AVx3Geazk5ADuIXjhESHsbjqNPL/5ltgTTWzUAWncSKPlrXc8JHQnwsu"
    b"xgDjv4/XtINAj0ccbV1D1VvZHUPM/+YlP0CDQ4Du5LFrp7nROYcHQYOfE9DC82E1NAdahnq7jk3KlNR9quML5RCKGrFShuENrpH4MMk24n2ucRaP"
    b"5Xrqsha2ii/dtyFxOIaziCIieKo7Jf7bKshJSYlHI1rsOybMUEcIqS+ma8i4eJmDpTiiNBPrbCPLcXvWkdYUJqZqiQApQIKfjeFcxAybaHrSpzrJ"
    b"SEyShEronGeCgkEXcQZHPCPKOfXee3+N54drlJxwpE+AA/F6ZyaAsmOBq6Ie5dfCja1N8YpMEEN1Lqt6SJmOIXNzlWP1ZEYsc1Wb3HL401WfOoGS"
    b"yL66zP2EsiEltFrQTVHhVqcNcP3Qm9av29HUPK5wUVAoUTQfO3nf2ZrSKiGw74nEtk4Byfd23QWE37Zx7iuap6Uiw6IgRRdKAqhszyhKrtQx13sj"
    b"LTdOZ+0AveVZNqFFLsaX+CSPiJLKI3fCZWJWVRpT/hZn8b3q2RJ/F+KlpEUcxUy01ueo7esHVJ8Q00yHkIASlPCRrZBT+J4JJvaD5pToXlvnZcOV"
    b"4g0OBWTksSQGCMu6Ke1fa3uyinM+/IayPrqdVe4pUOEscDjySvrdNEz04xSR4re+sFF311DbxSl4Kk6qw4KJn3ltf9OpqdKAI6X2955n/5ukan8p"
    b"2TnJQmi18S2mowlP+yTK5yXRP8TJNq61PAxYnakZPA4LECSkdRxHGl74MNiSmRHat5zMEmBBZoTYtH7eHQiDmsDwdKje+/CUhYl5QUXCvBJIksru"
    b"D3EWJ+NA4scm4TuzcqRGhAVEz1jkbV6Q5pajnjzndkvky6GTqR+XqtLcaKlhVsl1cqCfvUbXvaSW0X8lWpxIqOj3YfRBXaOR3rYJMHlwZKPGgr97"
    b"juSGcl25nI+fwUOW4n+ycVu7DKT3FGcZkm7GpSXF03n1d/a7czuM0G0+w57XpXR+vo1ZFvyFrpKKQ9MUZeqBjMKqj93wQThoRwAISeoEZKYRfd7Y"
    b"+6xS5r+qzmA5r99WXkT11RzXqUJx8+A0xTImnENZyDtjzFvCEF5r+bvOILfZMpzqGNm+tsBGlBQPuT9TzqtiQRM02d0qRdn97/HN56zobjfES5ks"
    b"iKMHmpE+LRgjY7oIomzFEstLSiCr14kpxavCMI7IvTquLh9aOSkkzkrgRircmAtMLsqj9Cq8jSRsYvDNOSU69Cyl1tRXKJlpPieBRm9T9uXOQrPG"
    b"oVKG9dyXu65y0nEqYyE5pKTegcSUrVnx/PgQDCzCGiv28+F+oW1Mu99pFX2tXsyK+wY3/Tk1DeIN9+WMo/zGnlZd9aqM40bGBVdGCQBRX18trzF9"
    b"Wx+N7Mbtb+nQSL5CRN9bx8JSDSZd6j+Lw8uHlH8GSxPKjWhuSuRAOaLAO7L0PkNwYxfbddSwdWCBCBM86BfEGnknnxmnnlslvwlxTRE1/e9vpJxI"
    b"7z5r8SijXuJ8DMnzWPQZ9+QfGUwE5VHdoXt8JEQ+y8odrClHmVWJRmeQeftAFyYYSNslKaSMlXJ269bsgvI9iu/mo5AJsyHAtwpOV8vM6TItiiA8"
    b"qP9CVntvqZqe79NZ/Fd1MNb6MT2ffLROmVSvIEUaZxDNv/iJwMrMK07+/GEJIgivzycm4UaoG7EZWAYDPy7EXpjyrtUr8hQxHYLjwWAfOKHH+n9C"
    b"QCjz1f0tRhjHP6HWxmnp8ph6i5QwBw9drIjhhpLte983FE3tRmd7SR6Wd3mY2gvF5VFbWFefjbXNVoIKk9w3aTH00yCRuQZdeLpqreUdKMW46Kwp"
    b"sKho8dmaT4eaZkyZljRNpCfBd3MJtKpYE06z/PpebxPhVLLQ5vJgdK9UhJp1TplRaLceT1AXrqyOUhOGgLdkg3Sdp7m6zhLsO6h/dv8364XeNkvM"
    b"9t1lVkab833WYzKzNuI2fH8vzDR56f921AZedGpKMxd29ZNHfHTAzZ2osMOk4Y+AkVAmyMqlkC3GF8BlOOsM9NmayVSAyzX1/J5Z71zSUBvWVERi"
    b"ATUHPHzPE6aFlK/tgJEbhV4z8+Xc2zLf/iDlsVD9wpsDRP3yawha5gJYgGPDJpMfUbx+mmnn7w8G3G4njqY9pOqJsE8M/iLy7B2NSSAAg51Ucc1N"
    b"YU3g96OPd5H7vTNd7UF5flyr+LUmSPg5vtHNAVvztTxe6Tuk28rv/4vfXU4Y3B1dlwKGr+bLTsbd3AjE1s2pP+W3tLYIdo7FusjLlHPw++hnjKWb"
    b"kF4IKjlPfuedrv3mL7aSHrZtbjpmtk+ibh81Hwvl8pXD9SI4FJsiGJe4HxNpfdO8tGMJsXWuE/dsPOos1iNWBhY93ZqN6sVQ0fFJehvYRwdKxYt9"
    b"Ktp21MW5/Uu/zUTBB1EMQO+bsr4nhcOQrDXjgPnnqAQGxKtBfmmyq+nGHnvBvY4VLqWvcUnkPQwD4SyZ3Xx0vIZUqP0pD0o8pczwKJkCBn9dbLUF"
    b"ufcDGcoSbrPRM6w58mjzPgpAVSq+x6TK6NIdVowTpfFPjPn+sa9Cy34vYbGON0Df8urruQLe6FeNQNdF2ux5tg12c4mjloA2HoPRXyJ55uBvgJJ/"
    b"gPKWZHC6SzKeq84FKXe++jS8t3jkbil7I2g3OcD13RzR8SeVYFC5OM9IrYUKx5Rquu21oPpMWrapyZXPXNFsc8omhF/gJKJ4bm2/PUEkDBiGXON3"
    b"XmdupwAx4TIsuvYBoumtbal1vQrIJvFByGMm+H855PL8T1Qx9kUkaMqLAKAMYeSfk7N52zxPS/pb9gysjz4GZceE7HXPHiQUQUHE7UG+ihUGirG0"
    b"PDOZK0JB7e6Dk2BpGfiUbupY7LhiJryYjQPFpDKr8Ke4iNnndZ9vh6vgvC8XmI+ekH2/Aflp6KfGvteHAwqi1A9C80bvPh5/3iBKl7N534eNZVBQ"
    b"UVUEXLXg1GvxxeyTL0nqOXDzaYA71j7bZARDxf+Onv9EtOOfyXDbASVPCnwtRiLX9MeT+y/C5t/EsibnDfKefNYpE1iQdks3eq9sjdOA57w0eXIx"
    b"viIszUez0FUol3xXoPDNn8M833MPzXPwM/nrUrcfslBzHmhl1ECEL14rjEIHxfZ2EhpRmh17Kc/+Yc696/M+zaIbddfxY1OR868BHuxXN+KeFiU8"
    b"r/Te1PqBZ+dkmff6ZQU+FSGWo39fN/PS9acstLt4SZqUny3j3+o34MqIKlbxeSgRCE8Yy48BuvFMtvMqbQaaYcyRYcnysfc08ZVMI/AAoXpxiNAx"
    b"gqYYiIixGH5LgTVBhJQA57Gs8fL+9OX9Va5ZCnuxylZd4dImw75Kn3UkhOGNFlU/6N4Vja21Q60F7fOssgiOi3WyaEe/SiEnAeoQwRfipx4Grr5h"
    b"o7VPsXPhzdhkzyw63hwDJCdjfiSO73tzChOMqrbwiQPs6rvmmo/fVpEUfBgziMrSHIdHQp2/lj5CiuYxCDR3TuGk4WuOCjja8OOPhvrKj1Je1P0Y"
    b"vnrG/nCOmkfYOOWxYIxUSBq68ARSd6XM6S00vpQwuTnq/1uwdISj4md6sZBKmjOOXdAJVNpW6NTOAZaX8gul6NT2RgMf0skYgSbvTVhMfc6JsGTd"
    b"JecNvGDEKLsKXLEtBNz8cMFDewosVMDnyD1wpODlPD8tldF0geVv5nuYzzbp0u0tRHqKkQ95yCMmXmkJ59rojIbgC1y/4uErZQM7MppZKBZSOvmf"
    b"V1y9IdIp/xkC4oGO+mn/+HqvHQmZbk3zfK5iax91i97Cu3+rpcF7Eu/O8JB4n9Caex/q++d4sqQMisyKLFbEetf7UEXwfVRj0ZAcfqx8WkTw9Mqo"
    b"NCFNn4/+IcEYPtfGSKkRyp+BzXDXVaVZlCl4/+Tl3pbqF0Dr0zsMEDV+RRy06c3EEbqqdvyqvYOB1XLRocGh4VPX2XbP66eTwBbNPelgTK823TQE"
    b"yaInYiBjfEimaz1tUAG/DAIamf70gqjlU3zrcX/o44DoC/UXgXCMdcEzd+BBvojut+NBfKUJYzANyyI+OLZAXL+8ocBxH7F//xSpAOSDQdMup3QX"
    b"94UikJ8Ks0J4broYAsO6owmWxpgvBvVhnhHn1qiQYqChFd4oXD7Vzh1dbdU2APgcDYFoOf4cfeFM5EqvdrU9hwo9LKodaR4yhlw7cBv8kzW5mwWu"
    b"peopyHxlEibiRJfTuzkm7XvppEisoqN5joYN9J+hSCPjVW+PIaowWeB6Cps2Xgdh6Rf3fgmNuhE2sRBMzZcB6Ir0gxz2Rb3+c9RFNEjETE9s/U1K"
    b"0vratdPquiQSO0xflIC+qKd8y4kYJD3pCN7PbdLnB/qLZtiXAWwt49NTugNODwRVfeAlFKdt+SnGKNteuO8tjfDakRdyIcnQA7vlDw4b9fqQvrZl"
    b"o4bm8CI3Dv5x0sJ9Z94p4LxRliBBijZMlrBYhmKVnfWhWtHF3MHJDvEAnnLJFsxJEDyl+Y7AXhwDyKSTQO05Z7sLXYGuZ3i36FykqprErBQW33UE"
    b"11sIf/Yb7dGkZSYlgoam4NerdSJ6Q+aHbudxb0Apa0CydwRpOIgQFo8fz8GPG/Uz5z0uq+TaFtD8U3wv2o7Cw0a/iEvc9Te0obofEwYu9bu/422y"
    b"W1j1BUD4TfGmxAmmK0XlJc35BdIUtgXtVQ/aQOzHNcOKuvGCFt9ghGqARtMztwFpTohc3k6J0OZr4DBujz9Ylp84mLTLwTcF4UQOM25YHxZqqfJf"
    b"rxuKF3I0P0CbIe/TznwHw3FM/RhI8FF84Qpq3QTlkspZ7rUQlMCQ8ZmUxD3HOMwrc7Cey7Cxn5ewV9P/7UDXfoP4nm18+WK/wbHRZFMenU+Hr8fm"
    b"1FArIyZUUJRFmSSuVx9pMmaZ2fAjjalOfxAfLSZOtZyrTZmeHdDzZi2ghhUvzS9fr6yCajNg/a1LZz33x+Ayp1lzQh7ygECO0Qy7bMplGj9N99cH"
    b"VSWHz+9CGc6LJJW7oZv9RNyJvWTpSqfEksBu1nDVwk/05ndFjbbU624BizPE8t61xIALx4WgumNl/aQpxvim57BsufCvKb9OxW/7da8WzftxM0f8"
    b"0t+QY5n2C4GL4xTeajpqLvNPbG8Pz8JC6Xl6n9PZnTuowaag7+nFbrQLvwsonm1+cHylfu3wB0Xz16FgqE5bjMusz8Z3FQhrhWS25dXX3Hq6eKUY"
    b"vHcnlp2bOFALJCsguHdTvSrmWBWAxJ7qniHmfIyI+AzUgIcJrxe7z89zDVSA/v3ZtXb8YYIipRR29WsqQLQcASmr/mq4DmMU2cjptTYktM+uKkKE"
    b"D2QPvP5z0wpLemBUkhJcpYyrxm1xINsBzJQjpmGufCPhD7y6xWPk21KUDxOnR5RrPhavQMvfRRnOp8OI45Z/VQHn4vrrMShF1wojpDAG9Orcf0UX"
    b"jsAnzpbonSRomCTRBHGsRUYDtT6/rrUhQrB3TYOhww/20QDQF1qnsj+a7y7Q1Kr5o1iapAudTrMXU5Qd9jHBvfCdtrOoufCaKR1DEQ1DWx10MwNP"
    b"5+cm0Kyf7hUs38lIk5A/RkFDH+dcfg6UCsGy/nm54hYBDPhhhPKKy10ex75yPakju/AzDZMsqNcNqvdl2+5LvtLwTuftnNOdTbhCiwfEzR4iSmiq"
    b"9iVj/M1WIWSR29rqIiPDbI9O7Xr2kIKjc+bkKWC1CXLbwgRtcozP3tDo0GR0CAa9/jcAB1JGEGBhusFZJXsDNs3iQ1mj3EcjGPCbbB8yDnKth31E"
    b"fzgP/rBVdzMFKeb+EgJ9r78MDcNzryrTIfktvoLsV/zSju5YKJiL2p0EWny358NS3zljoXOdx21Vep2nCPUei14lCdUR6ILHDxxX1n6adcNwRzln"
    b"D8+ehQIKpv4evZ9BN6cNkiyxKiPclMLaBaa+tMXXEnpJpCZZSx1GWBEsh4CB2piG+lSUdbRhWPy+0EueCwj5GW8LM5a5Nc79TmaJyIy1l8vtluVM"
    b"pWBcTvZc88hygz5Bt0vbpNMaxUb9qrFaG4kOoRKnaA7yNHgtIGs2Vl8iSZ0ttxIO5gVckzvgDvIArpHIf5oNiwt7AdMsOrPlJo4h8YOSaA9AFGs7"
    b"u3zOoIL4GkqoylEv5aSTo3+vhZhJEiU1hWZ8ZzcC8VKUMnAyo9LdnA03hqTHv8VSxKDrKrzcS1JnqPtDVt4jM6rdYtlT0P02HOBdwPvpbhiJVdRF"
    b"I8XvojVA3Pw8yx+CQ7QMwmiUH6kEXPe08u92q0vfL6lW7sKLc41npLzGDHe0qzSgMPJUazGEH+twtvUO2zszRVCDA+AFSYqivzC6AEM9cmblLK/c"
    b"PJhFnrcF/aI39PDQB/66YbkRBfTL5e8I2y4I4xW24h74MYD8AUbaY4Db6HrF1jmQRygbUy5cnFC97XDNxvQJEX4E0xhy7bY5htveNHcUaxtMm3Bn"
    b"PYjko7+4XF6cMH/QRlUMrjWsLE9cpOVEBoHMfCTwD0AEp/qqKazVioMJmJDRk6ZZrNkWnK+V22gDHL3nv7wFd3yW7TcJqoJEO4hkAabsqZkOAdCn"
    b"nqcUh/WlJgZIx/atCwXVqJ7IjK+iYuGiRp4Kuc8pYSycoO8UA48O77PssytZQTu4oVANRJolg3ekSYe49r5KdrB3ICj8pRt5OmuszK0FJweF9496"
    b"EMgeMxXR6/KDLjh+7QPyF1uXhu7nbQo7oJulyyhOn/9QUeohBZVL7IsW7Sk/wBJG8+B9BAajT8WSpT7gakH5NVtlzYbJcCQBMq6DUvUmiKdQ9BLT"
    b"cHwVQ5+pILsKY175R6ILavt04mAiwFqFtdoS7n7w4TJfM4qVOufpkCNRp/nmT9MjAKm7wKMPa23kgPRUBQNS94+KAJxpw/aHT+frF5vdNxmbJtIx"
    b"3jbItV+r5mPGRYB/J705XN5pSSy/p50EShi5VOiCdTKKFP8Db5e0M5ihDqjoYGF6mESvVdZUXUSWib4UX8I2mhYc3Mv4bYSE7bk1PNd2J2XSJ+Ni"
    b"aqaJOGX0Mx9XTScHEjvPl+ux/lphzJN2r70Kj6Aah6eCKqVPXENTdR1KK+j+QXrzW0K3m8Odzdcp8YsS8k16KEpH6F0bPJtnKFzNrCcq8SAZspxl"
    b"nHDCy1dpTX32fSp11p+Qa1ZKxiKFhozyJC8AN6TX2xtnLSLB79PrycJbWkHG/4q4NXj662TCtU80q22l33FcKkNgQZdqeXWJoAnBR7/l1MP3SOH6"
    b"yAG/PSnGr/60rN1M+zBzOH4+hD8p7EuHI2jMIgTPi6aBCCnIFEjYrP9TuAk/Bztrrs61oZy/xlRN4EDn26jrcHInkIclQ1VFJ9VPLFQGcaHXk5Hq"
    b"oIUESX3X2OnNAkY/oFx6FQJsvElAH4Ice7uCCGXZmFTvul6G218qfL6/c/dweW2K7mODaT7kTQYCuh+G2GcIN4BLBsr4NFhxAkB15ZexgCACgBfh"
    b"LHRQnTrDi2wiC9UrnzM6360piyfgV+SK3GzFoKccESnisB+HxnQyqlW8LfF9g6BytUDiS5sljQAEttokRf6tzQXkVPGhrHeGKV3VAFdJDN2XLk/g"
    b"PAP1WYBG4qz9EwUylXpAoVd1Q+BZl7M4tx4Es0L3w74d9jvyODT+kJfzqamViM+xotsfip5LL3PaRzOFTvk+9lDxy+qTLvjKR6mRD9ScifYWhgct"
    b"sAQEP6CGq6uVRd9mo5zK3nYWYsGq+n1orqGUQPO20IGDgezUEHi2wvkwiRKaJroB1TySWvUlXVGepjP8Epm8484TgNABw29PwGdRQr/65RoBvADB"
    b"4nsggy5CfklwtRFP+zAl6AkyuNGna4zgeNQyPEvf3aftulsH7tPMxoX2QVFuRWO58lGins6glzEb8lcV9P1Tw1TE1lEfqRIFSjj+PLryUdNfeKBa"
    b"Hml9L35ICDqwqd/rfklMEVkBttTBFst/OpOV52Fm3Q24TDR8qdYhyuVna2JlTIT0DjHUpXTw666x9dKZZU6baWhjLnE717tNp+qVDo8kpqNarCSr"
    b"lHnjc8iQJGyfhtsOp3xVm94W7bOj/lU6O/4Zv7VG1LmTgoCJcjZPHWkbRW1ZKw+hbCJZWgDc487PUDZlFH9q68suh4U7wdbfGkLzH7jqXImvPHMk"
    b"RJaMX9CAPzwiAPbnBuJh0OgSRA8+svtPq0J6U9BQHlRB4bwdV7lEw7/y1NdxYC1KpVLzeFa2f+uqWhXnQ4b1dr+erI1gVnH3PMt+z9QmMzsT+QZs"
    b"1TCpVmJ5Kq18F3J7K/p4OUbiofp316Tv60Ey0bduuI9tr0dZStOtpl02wULgTYIKv9dipxJT+EwNgZjnyiiXuXwIhANBjdHDdHhnwAOzhVfE+/aL"
    b"ZCBDTajgA294DqD9WmBU3AqOMVK+fVmLTUT9/rVgWZx4jnyJ6zdePyrxqYr/TF8+KoVvvwHEohVsfekQq2iWtWvBz9cm79L1HkcN0fQKKDx/a6Ho"
    b"8GsZL8e3S2otu7d0spz4+1DGsi1mRg+ej7AOHkrsmb3ZO0NP1GuMot3EPSSilHcdQmI8d2V6mLTN3LDc8GqBInzdEZBcu7+eoEngYlLxo8PKjl+l"
    b"WWYCNmw/6xn7+sqLIBl/liad4UIx0DtTtKkcE1bEe3lXPy6l6Dkiq1/nWSBSV3BWEOug8Ueu/Exu8QpBk9Hq85MLf+nbsvLJIYy1Q2gZtq9Z0vL3"
    b"CKuqERnQEza6pu11p5BVjcuCzXVpu6Jc5TK35nHFZPNWXv1OkUpKaFbRQU7M6IsU5071zqeqtno9pHUV40HpJa983RcOlS2ArAG/ZGRKBgj/iyn5"
    b"N7/lwvMvC6/o5wfIeluiQt/6H5L0Z2z9GV17cWyFSCk7x36ofiRtNQRctthCQMq56+3lQz5oMOX2J4IYjhipTBA0+cpH9pNDd+NP6XT0jjYpfqS1"
    b"ulTwhLdH6qFhsIuD3P1xXkVj8DD7FLvrQRBuQ/Q5AP6U4V8er2aZm3r7k9kU93ZCcNBy4oXNm4hR9EntNmrqlSSKYo4AD8wqpxhlkymYea1uzP1m"
    b"KD5hAuny7bFbqg20OIQC3gTCeK5DhU8iyhNS3XfI3OHjJriesUybB/rEYA3MI15DjuLu3AbdKKDEmosJgzQ3jNQN1SOk4vCcJpKxFLaC8bliRxid"
    b"XDJMerp/cExKIkQUoLEnkVpX3N42U2nQ+UYn0Nrtlww1z2evB6Ql12K9A5Nn6WoZCbjjyGtts7Gx1KNus4+KzBnqIE56zVHW9NMCweJ2T53k0Ovf"
    b"0kydt5gO8CpmPAXiMQw9WvdfhnChQ4ln1y97zWd3f3InTZJPVhZnjsmG+O/iPyMTN601hl8XEG5YeNY1SlGE7SM1CvxlI+cMvobwLaAhsDlihcWm"
    b"ymNAE6vZ4HasYimFr9Y38HeHTAUmf0qhLPR5rtMZ7BGTmOl3HLDf7n+h5w3mNXwYeM6jfn32GA1/kQthSX1cwdViZGNVohG8qS2wFOwT10dVRssQ"
    b"T8z+UETZidNOvENgX8Ddg7Csib6aIgHCLk88b4QtFlpeGJsRJnx7MWf5/azepT7YsDixxjaMhv8+VqiBrPqyMK1sPfcqvuiRslhQQhpvVkpLFNy2"
    b"iuhvU6Et+ktyjWLh49FjBAZMD/5nidTwbm70a55pVFcK9NPr1KbhKRX8zc3DnIwSanHMRxII8FPV7QUDpOolMUNIDwkp4QlsjAg0Vfhjvmcxz8WX"
    b"lM3iKUQjdsvMrI4aCMm0a+y3iDjecMPjV6joJVE73EH2skmj69s2wlslM5Ky67GctT4Fdefy8PtXosiuteNNoal5LcD2ueBsR81SM8qPiA0BghXG"
    b"nBRgsrwQCZwT0v2+E6HcYbv5M7h+7+PQFLRK9WFydfoEAvyCNRy8l9BxbS3u4/XK3zoil3X8fT/29vRvrmzkTO3KdcxLRe2zSQGlzxJpV59YPueU"
    b"WSsqq+m60cT0m0WPyiHDbHpWHtrZuBtJxUmvnsnET3dQppoj9qygFW6Kqvf0dBN/3XL+XYLXIN3xFeBz5X7wWzmKgtw+kiMCoaK9icByYXrzsm2k"
    b"CBs8PFXvY2fm9aVQwN0BC4iYKX8/q0awX0FTY6jGDyYQAuPKKtO+QP4lFnN5a4THY1Qzb76WB+dqlUqXS8MppGGGTGr99RmEv/BKPEjWjN5ks6h0"
    b"Ec/XVJKknQiFWcMnZSjlY0EThB6Ur11KYGroWwsxdJgVp6ylefRlzrhotSQWUouDWBoQ+rraIeJ0kAhu6lvosYv7+BHdfg4rLnYjvAr+XoMdk2fI"
    b"bYgheSr343EcmCu8ndPfizRTWAxgY9JZSqPT3PbXXYWh/cJb5mjBJ1F8GDA4x3gQZgIzVqMzBdoYNTRef47d0ELHB4FLrdr9nnuvR3AgvEShaoIM"
    b"2skuY/si6wApo2eoXi1oMXtZ4PvwGut7vhnr2XZGhs2L3/s/NyNMhENNiY+j+Oel3WnDS45p6lnmp02P9o0nvXW0FVGVI2uaiiUkCr6HMb44pSKr"
    b"PDz1Vg+9O8VbJh91Ehxyjrtjbjhr56SJxShEocVUCo4O5P6+1rAcxk9gbf9KF6VOUVeK8hdee+Pjdodw0f6CWlDIuC1TCeYzLbdmKsRq4cItPoqW"
    b"2jXKrwph68/gYf2sf1qxzgvN/1E5GSPwYfeCCLyxFpTscB8Y6ZbI/WpZJaoLIumRUWWsZ0l4Nyxekwq1Hn/lT6bUQGKnaXyPfv6ZiRFnbyBZ+ayT"
    b"QHGpIzLzJA8y3tFfghDwG0UOaqnj9XIjXSSC3vltc19RmwP+guklVR3IXIog+kw2u3XJKFAuPqIJMNgs2HIotoW4cWvCJ3mNdgRmcb4NJW8sVAj7"
    b"fSQrXA8Jz6bMSZ+qCBKreBV7LBt55ycNIYHlTzGx74S7lY7bqGiC+t5hDEvOCnmNkJjttrhaPo47taBkEbDcqHrUqWlXgX3weUHveb78FrWQfuGj"
    b"zTzlyQZIiNahsw+O5igBltvH3GuNi3sp1XSQMnb2a7RTUC7j78i6UorpDZa1626ILypFnwriTHcTZCIn4ZbsNeUJcxnBX5qbGvWbFcXNK/Hn7x6c"
    b"WuMBQtLAAHVqna8hjp/sAuF6JCoI9WP1QLRdkYNxk+0i8D0LeccGK1fm+NBtx2Yglej0xWgILgugzEr1YZUyuWH1EvEgMcZCThdXX2+1BLMifkL5"
    b"DeyZ/d2+Bbl8kg7UjRVJsYJk0l8SBMHfgPOMRu2N+xba52dSsFg/ihzJV/DYmyor+AgmIqHuWPj1CYKZuTV87cUURLzUEjL4daePqh+73X4BAUv3"
    b"osQRlHhq1Qk/My8MZ158vqPMVn7Oi+0Q7FrkkdTXyssivLiol74xHWeVK0+8C3NbmurOF2JV0Qj3biKodel9a5vjJn1KstvLCTttnW1l+tiikblj"
    b"Fv80x2Vj8W+PrpQ8hYO9zKOldpOAA2WLCOSzICs8hOTirgVH3nDpTxDJOpk3+noHWPh34TmInZck6WrTlDFcsNHxVfOHlT+aA+C9k0pxrY6pz6QU"
    b"dt4PlWnS+DGbHcmla5xnoR72giuc2eSwG/9on5I14+AU9Qj+dAM5UfX2+ZFpH6PNZvIfo9kgVsRO3c30SNU1bdTOTyy5PpX9hB9VLJUb9awMtbJM"
    b"6XvBAvp7AMKGSFS1w6XLakGYV52A/eRk5cyE3+Aeml/MGHp2lYTEEkKdnagEnlZiUGfxc4eQgoKsUo/jOPEec/8eF2Y/pR9W9GSAtI9oYfROaj8h"
    b"+8Nu2VIcdH+kW+dWKeW7O9U4vIYYWhLmPXTR1fsNaoKmUW5pDnZg8X2KZkRZxfnaFJaoqbVkllzp80vVHoEwUfwBZ0CHnPna7PF2Ax6/aQRnQkfU"
    b"8Shlx3x7VcBPS19qUqlZ9C40fKgIka/DfFY4ZVznq0BiWAUp63IfIximgEmDzN9ntJcbYkjrk/THcrFELr395a6D3gjuBJAuAldFz/jJ04S+E/Vs"
    b"ferVTEMumbOyOFKM58RS1Pl2l0AjZ7YunZu1RLK414HzaivNKE1lz5yz72tCY+jLhqCiAtj5tyq033LMXCUzLTVcNwG9Ee2A4lmWzlaYzEKHuzaU"
    b"0ST17jrZ6nz3Yqc2Ltkd8SxXOVDcJ23mbxDTdep+8KeUV2ERC4WNFmOFp8xGCfv1V4R1Mtz4d3YW3C8VoJ+AV5ERmDdpLX96q8O7ZZoiKLxafmYs"
    b"mfgBC+xxxdNOD4Q52uKn/9DAQsyw5TkYwXpJF19MEru7So5wqo5Wa0g7wFwetpyqWDCv1VRrRLAfahU6NX74lWEc8uRPn69vvvuuFG7nIWDsVO1P"
    b"qhIzyiFBDrPekK+8UgtcrTr3FXYJg+xjvO4gn8CPWiDc0u82i6g2z5HG2MUN9AhrIMer0upiZ8uicCwjbL6Qt+xliya1Tg8Z9MOzjj/As/f7AJma"
    b"O8M59XdtW1Sd5W2u3UdT5F7UD2LSvF+7uaQcZxdCwkwKApUXs7Ix0IERz8gbQf0ymXx1DyVN66BUpP5IP5HHLvrOi/kXRBhP+dQouvkXRLQb5ei4"
    b"lRFtIUUrntC8oIOjp3Kwm39MRtSHxWnRQnAKXA0r6kZbxRvXLzc/6AoamQLDEc0C2pAkCnoVWtvmn062zoVHZIKBbqT1AG9HdNOLP2c0ZgT8wSRG"
    b"xJscIUrWNjdd2gV1b93jdTxN9Ul+veJ+A9GNQxSWO0YDarR6kIUmOGGlrj2Z14TdtEIUsZ2yQqXxz1Rm5fNZH8bdVKHpMbjVWqjEBF0dDjspuGWx"
    b"O8nPYCg2R7Vg/25V0U7s4irbyoEwoCEH94kXgRk2PgX9yqmMoTRpIyuyhi8qW65H8yqHly8oO/xwlb91FlFXDG6nERzXWfzh7tTqAhRZbUALZEBd"
    b"JSjVVWqSTeSqsG3UkogH/BR6S0PBCfy37vs7+2zI9TytqtN86AexqEQ2kTwvnBrbo2kCqZaUtWRojG3CtRZXQyq08w3G52Ej1IFPKZV+sf5RNEn5"
    b"XQd1e75VuPTvjr2fHJzqdEzpmo+jKmIRwmU0xtI72lKMTADyyGC2QVry97h1sPheAGW6H0LtAsSqG67ETuCxRo2eT6XBhPcX/7DObyh4VbtjYd6K"
    b"upVYVM1Ved/5LzEih72DT/AJ39hqz5n+Lh6fKAl1+ROI2CpT6fFSyAxe+FBQYAIqBVmtidq4hSu+tI33V/R3HJAR5b4CR8TnxyrbF38Ew3hnrn1n"
    b"ng0L/ZMm34hzv7C681BSBjhh9Eq++FxsHkF0ldSPevVz1VYzSnug+BnxEpFXLTnYrzFEj1t9ofkx9JMNW8NCvC6gpYMZVJ7Xu/Fkt8hGIcSdTw5b"
    b"4cHWuyw89JBw1y96h8x+hAbDHDBLpw7A7zC3YAszKYUynK4g+gvMjhVxDGC5yVd4qSXONifF0qhjeY9DfspP7i6hBzzf+Ew9nx1LYF3AIzLE2jGQ"
    b"AYahSTt2t0u/O+9jTy08MmGVk1R+N/AVxpBUjrAdKfrLXncUB0QSnGSQsw51D0/4JX4HxAbUPe3m2sRi+GXdk3ntDCd60+6qlf79CXljgAFOesCV"
    b"vaXbYera85RzkS3q15icHZtGo/N+yyyXKS8pMxLUFU6xeKEljqlgXrG6D775DG5ZzAJk/47Xb+pTGJH5aH8AFvlQMminhVzy0+XrpgQXgCD3xumx"
    b"J9wipaQavr2erGoBtUrFShpqzE0T2X3dXRjn14+7huuSYcqqU7bWUUIZqzDT9svMsushy/FrDnQpJzdoTHVsU1uUoupiTHHE2XVb7qqjsBJeRoTC"
    b"TlaH9apdotxSu2+SBJavf7u5R3nYvlWb9iQ+PVTFOyceiQa86lzwFSHDtqDPpRO6EH5QO4QteuDuxILbxhQvH9oU36Z6m+teWxXKXNkpBYW//h2l"
    b"V+vsexaF4Md26KBytla3AaHjDJmYGyvhz2QS+rOonA5pAhP/ibV/WU/jCcgcfRwSk+RqMhE/aIyYXWi9/eR2VFqLBmwFV3UZc+VUF738edXDC3TO"
    b"wlWGhHxFhLdcbldcyIqWMWMPYow88fz1MGojQNlyLJHBp3cIvvzt34Fefb8zdbw4l2KKq4E5ac2NnyzkJ8XC1R2RT6+4EUGW6ToIx3HHBhS1Mx4W"
    b"tEhANlgHy5zIde7xXiuCj6+EtZ07HRB8CMVqfhrSpV12XJ6Sp+TCAktPMfNXpQTOfejNiEN1V3zgcJ08IjhdB8/XhTKpc4caer4YmrwpheawibEM"
    b"ontZAneFvNWRmlG7muIDpve51oWfzwImEDmdCr4UBWw7fYYudB7ELcBHX3S7sIbl9CwoekXXcyGFyw5+SdXIE0vHQ5Z3g9+HxF684exQ4WYzN9Ma"
    b"wXOVkiS3dpYZHFvK/tpwbpK6OwgSQQM3X2Cm3f3dhEVb9Mhb7FahAMroSV7Uy8XpDoMDEuthjM2VG9AswUp5EF2fqGAUD9lMDsRZ+4HWpbJblx/K"
    b"s4LC7cRX8AUYx5VRMsEGUoITBIn0BSFkQnembvRYprSrJRNj8I13bpi7AK0V7UP3MZV79PGFI4ibEub5MCsj9KyHFfeAEE+XautubfVIoPE/Kc94"
    b"e61YBKN9jq+MR0rXZd+NXYPxS+PRoCugIykeQJ7HQ1hZDWi1Hat28VUPlMdQxCJ0jtKiHrPFleUpTyswzY4Jobs+deLsPPmtmQ/PS7gvyUNmrx9L"
    b"dn5JdFqXMYCpDZ36vbOESaic4fml/8sH5YN0CFlR4IdYQFi7u/tjpQxQ/R68VLB9KjhT88aSOiMwMflY7wStI8KXApkD7SmF0B8Msn4YWOOM8H3p"
    b"cgpJc1qyJ7tKwNJsoxVeI9lzk14DHRaHoO9QZ03pFm8k1PPIoNJV55QD9Px3/1iUafqbl66Dxvfly2maFH3rCVRoprYNax3AMH1W9QGlGQSfCNxC"
    b"JRV+olbUDTjU4E6XHdQ46kLsjav6kjvqHIJ0vMp7NiKlmzQKFjuTvzUE/LFPbg+SVxt3xUeMl7V8vYbDZf3+RetHfzmO/zUfqIrX9giUt+qt7NcC"
    b"hIDUD+XEZszOBUGdvUb/VFfCgPTJC8EYQ2nfVTy0rFwC4q+C8Gxo+SUvP3jxVPxRPle6055ps4iGGWRahOzsLkjpC0vnUSncec69eSL3fmU/+NOD"
    b"nZzNPXnhnDWDHi9pkA1+czIrELMekXtRGQuRt1I2v2E75XAp5jQp6PiHHcziKFmptiFXZg9HU2pkwYI8WcfxmzuCCa1cvWmkU+waq6kYZmNwc1ef"
    b"0q5t+IFrGqV7gEdDZuOZtvkdhpP0Es1hCL1ABck83nUA50vxWuxNAvlGromRqPUQivzRYsd/R8jSuS8wV3AiMfPGTeSFZYY5rmm1fbmRRsT9hIU0"
    b"iwDKtrEne39grPrC6pEdOUXuI5zBKWNJp5QNMGP1ahbKKa4ZQKAKun7v7GurTgE/P30dV1iOHO852Z1LzOH6/G5OKrwvP3LZYCKI5OqmRpydpstR"
    b"9RbcFAGnG78AtZ/V9Mtv5d/ZvGj6zHBDmV/x2/+k729y+iDn2ddPCkryC07noUrrPR5emiGfiFq+I3AJBz5ZDMGkIPYfzefQXrRmeRYWGg9tKOUS"
    b"eGaK/XRwjFJ1FQvvevQX3UmWUHSfW6NSP4kjTXqUqbo0Wk24fvuuDRxMR84k9mkrXe58bFnfu3S5llG6gE0WMx86h/yQivTl0mk6zJVlYnb8oXFr"
    b"EGkN36t7RKPuB8QXhwn/cegvaSxHeRGRLpZhCX3uJ9P90nwAPUINAUWxMK3mxbNWA34hVDYz7adHy8ENAhR6SdX3OYvUv/BpgofxEnEy67WF6Jrk"
    b"1uWGoci930JWojiUV1pLRA6k9GJ5EqbFvwBenXhEsZHqvpmuyRlMIZ+s1EyBJj/b0domx5Fs133V6TdyMgolP1VQAPaWvTFijc0uroVfJOFEyTVQ"
    b"8d3knSlSp3oOaGDlzw/NMIoO153yGWXRtb7AUP6cCqRxirgtQRVOTU4FeZAeDCiJIOHFCs9GfMWMmuHtD4/T4MfiIegsQKBwUYGtBRr4gD5lVvqr"
    b"g4mU0rIMcsUOWQw3f5jK/PwtiLTWYEf92P5H8YC69btDBXbUefN99siV5VsRGF6gj7M+pQQ/GF50TKeJjrbpt+RbUyG01RuEOH4YLQeTO6ZMY/4t"
    b"HunxiDC/UsNBSepe+GHJiniUc9qF7WbxZ8dmfwvSI93mXLfbtMMBJ7TjnWaI9nFyP7nxfi6ZA0RWXskjaG1OI5rcH3d2GwcUkz//uMNyXyIK/fZW"
    b"+IwcnfFsUs5me6rL7UlrSPbQeO1pAoWCZ5T1RYrSlqNd0ISGehBFOihzPY9MF12tkYk/Ah2y4KsX6Z4M4lBMBP3io+dzz7F7yCBEciUXLhS/kdm2"
    b"PGCIJu3jQy9I/qUjrPpVx0ewp3QrqUUX38LurmKg/L5ig4NCTH6K71fHR1PAGx1ZZVah1YEShpfaREjLn0v1Y3qhRUvU+0Tk6YAvnsUtcyM7mBvf"
    b"mPANFb3s0a3ghznxWSIcvG84b5L2UjtEnrp7Xbk6XgX7TG5NafYDmvlRFvpmXFY0eVutjbP/mFlqSTcqE7GwK6//wUmeG7/ZtkfRFLX9l3qnv+HM"
    b"syN9g3VXFu62kmcwviinRhFFVUrxGYkwYYr686gHc05djqhHi6dwOh/R8Lv3uUwHwdq6iJvpZRZEVQ3C+1ywhVtGtNlRbxQzxxi3UtN+PRbPsRrd"
    b"4o4y9MFER8RGPd19YC+2WNrquKT9KNHaB8+JRBy9SwuiA8fEzTPgqejyzHZlZX10LakRbJqsHXokdnRe+FHh+bC6LBkRxD6Axojy/Mx0P9hB8uzr"
    b"lCMqMOYBvY7oGmK8BodgBqqosJLGOQgLP3bVCGlydqMSbcDNIyqLXHdtzRSWQ8iI3DHSXybZGhtF2+nDqc1JQgXa46nc2hoyiGzWZDjrW1IrrWqj"
    b"zDCIHCLph5j0lNYK9JMUcSFolq8xDLcJAidv2rBGGwcoc7z/CBA9TOCCi25ah15qyhGpMNa7+IPBL+Ngqys9WJIiXO4w3pkup/XWjEwGXM2uUO9v"
    b"0X/2cSxFdD90jYPED1lZtHHmtcZudixatR8WqpTT5s0KUf5NGoIRCbuOpDfW8GIIamxPT43ofvw8v+Kbe0IYPybq1+0DKWWmxCoj5PbQbIv68ZO5"
    b"9SFN+BVXOOQfFQU8mCrzDp7s4acsyid1I04fpC3uza+fakTctIjlslZ9USTJ6NWFIR5+jqAJV8+eIgP5iuZExEaqUZEc6Wi0KR24hKhCtD0RDFzv"
    b"aZX0M9Z7/Ky35E7XEO0DVOQmPWBl4FFwiaDEXgf4CsZ8QUl2P5jRSq9rFK6kWXCcND6c56w0kO3pTGMUeOh5ucPTA3IaVVfLkZHtYJYnAgcL19Oi"
    b"rAch7zc21PhzC8joKj8EcJ4VlO4wsBaD+DrhbplOqyrcgq3XhHB21S08fasRtbgt3WzF5DNmrREEqrgfwm9FICcUMeOXDHeE33jyjVFQCuLpLV0Z"
    b"0PsiQm0agvr8MW92ahtBOhXC8g1BfHJ8KjUth72Kxu7ewt6jknqZyWdBxpnoXNo5T6hm4WhDUfd4ybEsf7ODbvBBox/8JbNXOaPmm4AKSrps6Q71"
    b"gE93DjbfOMoJiSatiLfAGIPxpQT7GCkYZIWavMe5ba/m9qhLda1ixSesylOQ85fRhel01aG1ILbMgdsSbvDQOKBzKVfHIU+e4Yol/T7WWN2GP4rd"
    b"/DrrK5t5u3SIg927WwD8yoItfBfbmJC+k5zIMvHbLOPklhIfp9YKiSvObfi6Pdvqr+8bQr7jCCdz+QNyBb1lJ7egLz7L5EKZWgTpWy1wxGXUXYwe"
    b"3KC/pd8cZnoWw727Ha4LzC4lJ45v2sIUuezuCiJnp0AfswWVlqp1NAyBZyTRcGawzrAzpMy0pF/wQKAIuj5jk3J0z0+BdhIbiMaBmUPg1cAVerUM"
    b"aV9j8GyM0Ecfu0VB5KTBtllgYnf1H2SQmeqihCNfHcsuTSHTKtf1emqyMXJHUnAu9W/ozlGX1nme0s+wFE5cuRgKHkAvlVNsSNYgJBXd4SENEw38"
    b"oEIjyYaCjjmZJIA/49XsTQpS1PhnNWZ8gA4aIDxtmr22Pnj8OggfvowzmuO4YXqWlcSfIpmCr0TZfVoYoL70U2eirXLZAqd5BeP0cFfeP/f3pbXF"
    b"DbgkcviwUwWeGG5hXZY4mwefXI/qydGREA0oMgTNCTnN1JdfPgXu/EYxvExeQV44e8yHg7Y1dVZ9Yg/w2YZ8l8V9QdzekUlB3Ztfdzeq3+Xf+pa2"
    b"KUyJSU3419+4WZy3lYzldzGrdtYm2i3oSV8hVY3x4/hynvQlQYCYDtUVuVLHv6NDsMEDrR8P536yht7s8WABOx1+yWVXUdpXm2WzgtQsl5Bw15g8"
    b"rWYzr2RYUVhfz3xt3nPZxVldF9CP75A11lXGbTFiAENcHZ5LqsN1mkDJT9ucD25niskEYFRFr8yH5wVQ4SmmcLQo5C+4Zj51bpV7YYTikXNLjOdW"
    b"a6qyG6AQ74+7fyXJuWPyitQPsD6OlYauJBZta8w/hCBMTjqb11ejA8MQggNDp8l+u+WnDM8TP2UyoRq/URyM2xBRvHMSQ/jIxLHybsn6szC0DziK"
    b"9Ly2BlUJfB6N73m58tFGrSHUHySbKbdmMIKLW7H9rT95jwoTYoBhkIxVwB5hr4/PT+2q59YXpzBN/KMY/NMV8V/ta+0mr/ZZfhoYjt/aRJAfDDNL"
    b"pv1b9qArKs1toKjCtOVTiI9kEq64WbRiAxISWnkz9yeCz8dPfvG15dzdI6f6PMi+yRaHD/Q2zbVSfCuwsSZ++HftW6TaVEkgG+3Xs2kQsduF2oSG"
    b"r94PJWEC0efv9P6KkwExWf2ux9cbMNtcKDgWD8EGsXBArehR5nnv4tAXjo8bftyyFXtv56eJcs9XKzH985tTBO7E7IpwesnZBkjGN4bDeX/xzlT1"
    b"X6SeKlVQwVp1qiYGq6NC+K6BaZSOzY/KPDIN0mNSKXidTJ3AtMooKPcLOXtVl4A7NR4EuI13icHVaLAW/l2OoFVTYq5fH5un+1d5hO0NSZ8D0jwY"
    b"q66Hh3wiRDmNUiXfa68sGty9Jn0riNLdf854aIXrLGw6K7BYzSluCDHcfs4gOGrdB3U2+hEMzB0SATqPlDVsuopqe7D2mZ3dFaqK6F6Mfy0B1oUW"
    b"j7OCtMlm3UNdbAi/bZKPgfHc8C1NDJXs1EAwAn3hzAqi9cY4jOLf52YL9iZaDMOwG6O8XiWsmezifxrKBLBR0+Y2WNwpDl8DpYF8+EWWiAnjFGpb"
    b"GkTIeNkN89gUZqv7W3M/CR3dQqFYtp+o5CCEASY+31BgEdlvU2I+t28E5jBNhCmo5Uuxb8vSI372HaQEk7knroOmLb49HPlZ0K9opEd1FZvOJy54"
    b"VpXjFEbNl0mobRcj8wBMYMdDifHhYorrs3E2dXg7hios3siVmOAxhHWRmrn8pxqQTMeZ883wOsjgeqJjGnR/IkRtFTRTUnbcQyiUwLNW62LnlDPm"
    b"VD/vyuxa4TDpW28QW/h8klS/9TR/e46/486XyvzFS5AgUO7cgCkxsAR4w38GuA91+wUGPgbD8wsu1AKiiCWTpEw99BLo1xtu5n//7//8n/9RvV4x"
    b"3f/Hf15TVSH/+T//+xjbfCrK/1rTsS7/5QPQ+/gvCBLF//Vuwyj8T4Mj//U+oX/bCMv+1/vE/bPNEf80PPPv5p+dKIT9u6HeBvnrDYEI8Z9t5u8N"
    b"CIwg/zQ0/O/mr1vk3fvvBn8bUfjn40VR5P+f/+v/rqZx/68qzcv/8/9tDW1//+s/XfY/lHEv1//87392b/vdl/8a/46u//eeq2zrZv8XDEH/QUPQ"
    b"v/cV7Tb36f2v7Urn/97W/F/H2v+P/3xJLv3X3+vgP1H57+yFMwL7XwVESy8xs3+xY4SOYlj/n82G+vv+K75PzP/fQ5psViLVSVYU24Ka0A403vZo"
    b"M+hEN6qT2oJN3w5c1mvzgVFUQUcuh2NWQdI7k8MUiOH5jWcEhGltvpFsQWFCSa9Lzb4uWcJVkA2tqKY3dgKNOepr/8pTtpZSwWk14RtbTCoSEShT"
    b"pHc4S2Bu2N/ZmgadpDUmkImoXih82s4PzvkYRZ6H9kRRGRYqPkK2x6LXX0DaQJ6o/P6WrPhbEu+MROXDC7AsCX1rxraapy4paeL+a1w9QIF2AsVz"
    b"7K9lB6MEGEj7lepLhUqoxnAlIeWlIEnFGLraRLqBS3mTsT61BFlt5W2Cz0kuh4zkB+QhMiGqXzNtYfsVdHGaUI6ZclT4iY0YMeHrD6hzA8ul+9FT"
    b"CEKZbQ4bgFLf6wWZYed0VwO9Q53ahOt40hW1UHBbMs84RGjO45aFJexwIlMB4VFY1Pkqrr1NtCM7JILCoF6S39nOOTV8na90Kbl3tyjjj935Gj5a"
    b"VQA7KUDMrIuNEFjRZnxflNkz+ukya0TChvLfkBVV9gkuKCv2OO13EoL0zJzTAFl5JczgNQlj8DRPgP99vhkSMjuor0Hq8hIAks5SslYXqu8ssGTe"
    b"R8seR8gnBQLFURY+0UwHosDfjyRvC2ROOsPdaea6YpaCn3800IkmPVuXN3Xg4CcglfPpO2JT4co2ZxxhdYAxv+mR6FEiwfLIyFXUY+oTxWj3Ylvk"
    b"FDg+C9L+QVC1D9fhil1WIKFIH0qgspGnSsHep2TCCtmrnsEorK2UYhBfCyb/sVeK+e4htcnbiFwvhJeVxewjYtmRo+AcG7Csz1bIxoBNEGtZwhD1"
    b"tDTO53HnBbim7yzCLz+DJD1UWXKg0eKtG5esy2AFKs24ss5I/euwV0y889NcQH5WeT+5jTzxztwOTP0BKXqMOg5d2S2UFOibiyBWhGp/g+EKT0NQ"
    b"rUFVXShcOuz3AH3MHnnfokuHKPaO97HTbdHIbrHmx8nd9b79aBOfQ4WnJH1Wyxqrs1wVtl7SZxoaiDKNhojcGIx+FYdaliod0T2muPjh5uUHRTvB"
    b"uWKGYshL9KeDayr2B5WKy7Ku37lpIbiDp7g597cSfOkptmMvjtTMgjcTDtt517Zoi6iJiyjxi/iRU5NTUjM1coupK2uybSx2JkpTQvtQ1EAWsvZQ"
    b"BrZpUW/5W35Zkf1JqWtGrftGtrmsZsQPw/mMyEJCc+nDSViLBkpbbihst3jS/AMIJHYB0wM265irND67e/5/KTpv7QhhKIh+EAUsmZIl5xw7cs5p"
    b"4euNKxc+ZoX03swdL0j5OaiJd845uc/tsxiNimghnm0ddbjiR0vJ3/IYAz1ydAV/BZolPD6u5KcqfWQBeRUFztaojZSDE5fsDcEjUreWB0wobw32"
    b"wDQEFfDksBg0KKQYk8AwdsIeMCP+4R9JvekATU6Uj7IMPtcflZzrYgazG9kD3pYHCwbl74anEHhjjwoshXx+WNEzqllioUmZtaSPlzCYI4ZZyd4X"
    b"eS/zsZ818n7mQ+4bbO6oNU+dBl9UFriE6sE3yz4NFZW2CxsMGXXlhrzhBDhST6ynqO6KPMMmkXY/DZrRiyDTlXoZxmWlPrSZS0Uifh3b+To5YcfG"
    b"H8/eGHuCLJlmv1v+ZkYm7IQkRMjJYTme+6DUgfHkaRsTJJnS11GGr6IKMWE3F2d85YPi7OT74Slv8nSS4XUJBafD51Lb58I2f4qbp+H9TeKFQDWe"
    b"bRrkp73SL4gzeGs+QqmFZ67n5RD0t67gipuw6+7MpyuslsamJcu/4MTy//+CrF0YedebSL/+yN7G5BtZJaFtfbltnYgXJ0RB1oQ3U92N6U7XdAyf"
    b"3P7ttbQ0sGyZs0W9XfJWqjzxpQI2peyHVQc+49eGNpmiRnJjgr7d7+nnKJjkEahCR8bv7jkhYQpGTLH4ZFQ3tapLJ+U8kr1+WDe7gFAbYBW29jEo"
    b"fZC5hmnmBXb8e4jUk9YFoEfBUpq2s55lHQyg9fozkFkIbVQJgu7DqGApfTNSTP3gd357oJeHDwVoNPwwH7hhQQy89PNd+vSoY60iLLqH76GofDi8"
    b"xf1RQ42uDz5GYnTSns5z1U2QU5rZKtqwK9y4pg9u3/6rWzGeK2Ec1ZaICve9HHeSavfjbnesKsf0cbD98ZLuv8AnGSJ03Lx7zPW8viNFlbuoavYb"
    b"+Ikm0uu2UZ5Vru6opdh+ehrM2H3t6f2VicAzXcEXKudeGuG6bHC17y7h1NquFc+aIJK8a7T8UDpC8vZwGdYZBrrlbh6xgLXLFqQc4ZISV76EYV5f"
    b"MWrYm+TOIaVbTwmjm4nc3QzibzVBd/7PjOwWtr9bEnGnpsZAt9a52bcuje+mAwr6JnPrvDr9oenrreR1YdaH5RZIWCC5HM8/KW5KZSPmflY6Vyw0"
    b"ce/cnOPlYmEoLLQxge4/juhOfkind2f7K1+L6AGpGsz5sziNi25/ITsj6RBtVBeyNWtdtgPcf1m1Kk35IZ4PLzl4wYVzf/POFAtyH/lJb++IayLZ"
    b"872jsMcWoZx7ivakDQ7DFcJbvYOVxtIKbXDlydEHIKxt/SSQQzaimonQQXK8uu/0nnVXbrYno4SHzhir/i6REayhWqpYHU3FKXg7X3H4Fwb6egqh"
    b"0++YIzXxZPz/FrM/ABfdJ/zsAJrDK7OMYRvlZlQaRIhdpxrVOUrINJfyGtN7qHstOtiM3RVeKFCvc1WRPmpKGNawglPAocfYp6RUbfrRJGT9osRC"
    b"eaX2hXuRhGoKqk6ZAbUIZFzcO7FnRSHCglvY98y6bJHyZjps86xOKeKhR82ZLwLq+4aLKlhH93ym5RRDJA7JmPTtmhI3cZjInnjsdo0RbH+rL+8C"
    b"B5+7BHRwUKPxTHAw9WbrOfehxYUk5hFvw+h09S5XBCWrZ8VyUyHF47ZZCneBxg29l6gMBKHzocVd8zN+YoMApOd4RExpRMADwuz/mLRJRWZIfvYd"
    b"J+HQKllb5Or0Ot4Q9dEeyDHFX+Poy7Dcb1Wb0NKeCyla9+MIH105ure/caT17IL3Ir9Y2h3bMhVGKL9wo2o0jeLZmV/OosgsITYelR+RGVyctI3B"
    b"T39n4FGedI6s/Es51VEjUBNvEocrCt+9n8M7hYjVbJhyFwyiMZh5YPXVNo5EP6xnOLjW89x3FX6tIf5gHYzPj3AoM0uEh2UfLlgwQ0xwyPfEGmB/"
    b"jeELLauE7JNi5+lw1gUTnPPwQA+o8mIWfDVzPHBK/gHL//6gauj0iEao5odXys+NgBxZvTpvfNe9SKsJwPeRGDUBWvre/p5G/jHgfpWK+oGpEucL"
    b"oFnfS3zsmhSZFvhtCK6KAHYAiguo/fMBdrnZYfK7YU0lUklBgM0J128tAfs7B8A3YAioN08SVv0Tp5sJRr8GxXwZ4ZpqWn7lXxBkm968mX70bzxv"
    b"s2aBz2bR6vwrXgePNjYkA9ZKeZ3tJeL7ET1vFnTR+2rqpHLy59SkmtKEmm3/d9u9tjk/aKsGUloa45pBn0iTiZT2ysr4utP2/rE+at9KNXhhuwJb"
    b"mgP/FZXG2khWZp4r0Np8lMRIklhYWzGIoHWb6KUIFQndTyN6n3+yYe+4Ef0q+gelNzT90NN9eVr8sop0nbiQK4xKluUXsbb5QcSSFtr750q81ugI"
    b"5kocVKm3Z4wDo/ir7yuzBYMULVQq//UwOg4aDdU6cYKe1GecyVHKWCeKyZLjUZPYbyLV5r4d3Q5VNfURXJOVrOm4WkezPMFzyZbNqqjrQpjxubXx"
    b"nUp5eXki6X7wsuCQ1W8HfQNymgR/bicizp/DegpTEv6PnrzXO5SvgtZ8xsI6d/+EXm95h7RspXZrnpFAaiBEds4sddGPkLJt93WiX6H4pAREnmUO"
    b"1dBEKRT8LXxu2fjDLwN02Zc+ps5eOP0DwnNjdWIyaRql7X20nfREzGeKDewwwWlut0wCvstW5YT3ZjM6RqL7Eh5JQr2h98lv/b0dbOsYoluTTyCh"
    b"+BFaV3Qj7KZz+kq4RsvX6ri+jg3pWk7jSJbrRfnZ7PrTi1QdsXVJtqaKnY8iP7N6IUUyi/jzdS7KgH0SOtStBUHU3uP/7Ze99mIe36S1OZ4V0RzQ"
    b"pmyaubcXjOl8iLZIYAGhbYOJgLtxXnM+O33zhKA5PBUUPVFyhNPFqt2kkFGBtfd/unrySZZK9Xr4s3w5EZWkz8RH9nzd9VR0VmunpMg2gVeUOZhk"
    b"Px8y1DuKma1U71ExIOBUb/xl6aayZjwZfP9ESwZHetZujUd3x7H0El52ak4FkYgoI3nIlkK/rEKpsd8Xy38d+sP3zh+kC/f2YAdGb1sNFqYUPsb3"
    b"VHkCEzlF3adx1OAyckB0TPCC4uLk0h7ycRyJFXIiN7jjJRGzS81HlL1dgUc2cDTOL2PH+MZPVkXTW8Vq308VTJU6dxmRKBnzm/hvmNnKXPp9OX0K"
    b"ugsjkq9Xun5ZTrcLCdkSxzPSUgSJHFxH9kmFZ7ReKUJVSKkX4DtQZXPUnYHQKrQmDMkhl2mZWjuZUObr1BvYMmvsKpNRLu6iGStxujmdcmTeoQnf"
    b"1nkeIwJBVFAFfdjwgWKl0FI/vhlPfSayZSa4sH+xuAcrOaQrS+j7a2dkzw6c2HOJ9taQQENp9EBG8Mvi6bnCkMrS/gcgYnTHmwr1FEcWLdGKAv42"
    b"ALYvbsMGybCyP5fgAcmnHu8BC8K/YKi+gpBgnk+3dU9E4iiTaY+ef11uQlZxJBFB5vFEWCHJ/t/dDWzVfksstDSIz0kefJUDSAuJBxuRbTiOB5em"
    b"lwpRDrv+imb4gqi/HfmYtFFRpZgLesZmdyM1mBhj0vpjAK1S5aCIhdWbXSUvCr6/D4BTR9fPF2L0WftlrBQjUNOmh/tFGXDlG28maePa8l9OEN4o"
    b"cAdI6Z0QENwb+GJTM0PXRcR0rr7LDwNsb1OCaZSTQHy6lb/fNZtcRKf44evYH4dpFKCNgQ/AE5U73y1vjLAa3HDQwSEcz+UiGchFINY06EsOdWpV"
    b"lgE1KqgjGF9IMNXbQZCekWbUQzkwl281aQS8hUAc/CJtCn7bu5DYcBBNFUYJB7FjckuzPcpxhQD5X34NUmD0kqu2B1n1UsN2qKIw0G44g068OS9g"
    b"XWx5IhGOmb0rsDQvPLh+swZmQAoSPhgMvjjtJkfD53Flz0j8sar4TltpgU6XEl9v5BC9qYqUv/VY7gEKUcxB/+6wznhcwmV1LJ6eSllWMhMh+I6k"
    b"+YoW3N36/pljGtw/Q2zgzGle4eeo0qVVpsk/4VmeZZjDcMUeKE+UyeGg72VA6cYpZywsKrV3JdR+w6NdYsDr1Trrt1f81RGglCv5rvDOzJ//JxNF"
    b"Rc8taOH6N2tpkR4PzWxbK1sbthKL8fNrJ83zuSn+khx9TkZ9oR4HyBZelgDtm92XXqQvN0nIIlHN1neHnk5w2wpp9xhzu5lEVcMNw7WLpEO5sAe4"
    b"pdv2V41Ce/YwRQoYy5TcQ2Hts2FDlS0bzl0uv84fuQl/jhi5DLCsLXBw713j5yc6P4oT39WMNEcVzM30RvA4YRXqF/HWgDvW4AqwbUFeBfmZbrrl"
    b"PF6HF9KLVXB+1CW+CljBNyQZBDLBKhUf8jY0eAX3ZgV7UU2s+oThBF0+Ok6HN5BCBHtUpyrrzfDqi/azqRgTQJNEZB+uQzwUk65l61Bhf3nQhpQR"
    b"2wVLFnd+zDv/o0Nj+dLym/Y+2Q9qY7XOYwvmVQE8F8SGXXKvD6D6YhJeuVmYkTExzMNPX0KkRLVZzB5uczd2XUYWgEIuu+QUcgqBcy+WJAKMBpIe"
    b"7uL2LNsk11u75lcxCZVMJeKyITB/8Z0jKp6ssR74aJwzVzDfZPu132irJCDHEFMH6/xjxMUAP6m0+T/66eWU8zP0gJaOC6hUeyvU7cdad7iztrpd"
    b"dPdyD6pAz0Ycn09i+gdQBo9DS7g1KL5L7ydj9FuZjxQaYHGuXF9zH2+wnHcMGPKP9YbdTGhc68Cow+IzoKNIUsqWx9v80mOIsfoooaGM9f8+jJlg"
    b"E6zxTcUsNJdO8Vsg2dmaW2Wq6eizRlsjZ3cBxb8iZApEOt5thbvDV/yYmvJB627C4BTj7UD39377uWafJERUGFviApLnpwK17/dElCc0U+dgLmJA"
    b"K7mW+tp2dy0VKAEqcAx1gB4xElAyKH1xARkinhtEI6IgnoP8QWfWw8rmQWbY1SHIpbp4PJ08cQ2ZqtTy90lDo3EjpcDHYThsjaC0VanAD7ztUdU4"
    b"j3yEdoPdFpEwb8APZnNfYDckfyxGUEoPJdoy2zs/b/oj7YCStSJ5jTOX/r6SpohnuR4fyyJ1L8neCxMcC3z9BUpdmoWaQDGxRKInm2xa+4Z1zKoS"
    b"Vj+XlopBT+fnaxLpSnoKjcGDnyMI4PJ/bMxg0Lk3PSYnUOAngLSvFZ/paop9I4cA626glrg37GlwUdSb/kMK3coREqA7IPUNt00cOKo0ZYrG131g"
    b"bxfgxo6jfdEwPMZarjAUUOSeC7ML05tyrrYOF/U8Gn5OiLJ2OmFFONo9m3ea17W/MNiBvm2ZcJC8DTLLX8OQFE989WS4O2byqNSxE96IPa3ajKH6"
    b"NkcDFuEtpjhlzPCNcjrS9pwozq7q4WgCqxziurK5D1wksDRwtPI5BllsQpACgQjqR02837FCoEVmNaaVclzTAsxXb2brXjEGozdjDRWZvkuFuC2M"
    b"3ZLyTCP3CM8mSoIaPYTJp5VgfDub4bIvrT2anU2AVT86atGw2mUQV6kvqbVI9GORsKQsWODtVO6FBir6N6eAmMAgXfY76I46k+qqG7dwA+GXDQil"
    b"7vgOm1t0757Hl/6heC60b7w4JWgaptbRjA9LDJFUXMa3MaVacSLsLlqbo+/pjU66r2+fiq1RN+kMT5oAbXuYVvxCNQ15KE8/m3BW4fUivI7DeK2x"
    b"7PAEX9vNT/yDTwb0CLiuNYlwibnM5HyemshxJlE/aykFGq5An4bKQt/c73H+i0gG8ytxyH/5BB9Sypx3TsV+c5WdMomQ+0Rvkk2I4rj4VNZoz2/p"
    b"mhvVmiqM1P+dRsdm1Zx0xYzM83OU/8UOiXy2Qw0K0u8odSD6fCawcBT9k8XKjp5A3QHdiSJKNz7e3PAcCIBwwtLPYVBnZxvBDQS+I1qXWHy8auco"
    b"woxJXkzWqggVaBM/0/c3becQv7H1tglI/X9nCwpDCCpPpCbzsm3m2ykrIL1G7ChsjBQB1mf9DznQZ/+IMKKx5u4DVLgn2WpCQPwJxntHyyBONure"
    b"tescLVPJihVTxo41Bm0xiolXphGJNQyKKhqB63yiDdVy3lloYw8THnfOXOtBoIFiHltdLs/ochVaql/KGLhTGFVQv0lEu1Du8tLqsugdVgXJXLhN"
    b"9/MhV3fRTluFJkC2+p498QR0Km2ZdbmvydkoiT3PGzzd/QppVsDomnK/1HCW6VKaz9smB5qDvbtnF6o+X6j5OAGhOwyiCg5fAwIHAuwefpXnNEcG"
    b"ExyzhDXCYx6ef0Lcq/ev5bwIlxIchgoE42S2u5FDE3YuT2MiDUu/IOvqRniCBdbLXEV/K+bsFIRbwM6BBzGUPjL3sn+AxNg9JaetM5+dk3qowq63"
    b"RLy2+I+l0ViLgbVEgwZYpUlJPG1P2Nm/6fUeiEF0f2LxPUrmm1oUspTC0ibr0/Qwl1q/Mk1kQyrvJdbNI+rQcuhIWEqWr1Y9qwG6xkaptb+I4jSa"
    b"0dh92DVjcZKXXGFx177UOUswT5sa5h4i7PsssxTiGubBEHCOOvYiHcjdQe76dL9w8zaM1BZkq1EtSVEzgNHfYw1w7ooqVUYf3xigjzR2cY584u8B"
    b"O65KJl65gBhw+r42PQedAPwlDQKyfw6epHiDvTtBrp1PfyvOBIidkwow6RHBVzfRz9YPe8+Ovhtv2zr6r5kTN5OhLpm889uGsAb7IsOfXa5nqCgh"
    b"Mnn27qgD7RB41XpgW17kbKPPLjJ/M+trfvGncUFqiTsON96o8QOLTz36if6x+LJtlz6nF15o7DdMFgJmRPD3GXNHajZHQUmonrpBw+/4HMp9sAS+"
    b"Nc7DE0AJKHFaZaAEW+RYa/N7jY8CtlsdH34UAvp5ejEnEqk1lpH6cVxzhwLiR1Z1Nm/0x/74wm/9TPuVmE1NPlQZfl7Sa7+4INEYzbLlFXRF/TRA"
    b"kCzjp/xl1qbr/EaYhjfDum/sO+tlMKhiRUAg2qjkh/gwo6KDUMa3M8lkalvPswN4T5uqqVmDMergppf+PPUUfqej7J9cqhCLsCN8sSBsPZ//18Vf"
    b"T7whjEXktYV8PsAQgZLoLHilIivJpP9Bxy8CqvpVNb4qCVjd7euwTuVDOAJSXokSUSpM0VmIpRkqy5ZTQtQ6JykXM/El+eB2PZ8mbrBF/IiVSALG"
    b"HdSASKvByBy/w/k1yytuKmXws/Hw0Mj/MGwS9Ol1wxhhCGYHCthbr/nxJy9RPgqD6vFJjPvCvKEDmIohiYaXR1aFcmbhF16LgVW43UFAeUMRcUOF"
    b"FeJdp35/5JJXx8qy7D0YCWA3RDOJ+9LKze1F65rIdkHBTkxl6FOcWOQda47va2PD5ltQ4khXeJEcSTACUsHSTOA6yWn04Nf9YCiTNumyfKBrEAZW"
    b"CbpB9WfQtog4lt/8n7Er1mLtT+YNl9uvlGtOmybmBqxBekG5rugCmMH1xZEsCn0MzQwSljZdMwO8n9uAMJj1lHCvxO2D+uecgWXIcxRH5q15xotk"
    b"AOlI1P/D1quCeyApAPozLdJ6SzrHX2yRsNuMBXECaaPYEqB5HDghZ7sRi8oNqXIKE5QTA1NKqfrhu19dGgEFjkBnr/Ulr//IDVg3EmVtIHTiz87B"
    b"dZSZfho+Y19QkHlX1Vk0H7lHSsbd508mslOjFI6P/aD44b0P8Fz+NTTAu5LuJJ5QMD4yRNQjiMcDwPcEFoNU11PYNCCieaeTS/RIBVM5SokmmcKg"
    b"GQJ5eV/3hLoj148PBOQOpZOyYhkmQgNcCHA1MSNKTV6S5brS7NIm4lOMcdqevF3foU38fWPgHSVp2wpXHCXWdxaKt7DUPt3xIrhjjIfA4JvrCvW0"
    b"glgxqPMEzEh8f6k/H5YdCW9xEHXkAS3hx1dyfW5Jx/PLiPYwltU2X8nY/D00IiXk5gZ0scDirdwIuMxC0OcGfwPf6gzeJUpReLDJz8X6BlqidJwS"
    b"XtJCjQ5T6q25FqA2wJ4g62uGQShbLEjCBEF9numovlDbf6E4mMjndYj1P5/Ll32H5k8n1WWqYyTp/YiRQ5/gnygzRjr2xCInAQyRnrBq1PE5kWxy"
    b"gBgxmVdQ1K7dnU3bWZPnY7Nk5y5Wh7toiOykv0MmqkthWVnP2cAUExTt4o4E5HnyEm9SZTIgJ/Mxv0pvL6HusWdbrtmPijLOyWof6YrFQSx1Ae2z"
    b"sn+cPo5cCKWlp0dTGjDwD7V8cKmkEPhRmXOYaI62WdkKr0qrcxEcYri10081vldZqlAFEXkb/i70Cms8AWso9X912t5G1dT3HAccxOnrg6yjjP3k"
    b"WSvxg5LbCRjkGrOc7DLzsNRJrva/vqO2puqMzcVDLv3bjF96hfdXz5n4bkeBDlrip7KyeZb77oKn5ibTTw/JRP4Mxg93AF0qGS1g4wVE6+Kxt9XY"
    b"n9ssSnvAV/KGQGyCRALYEgYkdgas22BMzOQT9b2OtXfJGQ5MD4VVevI3Rj9izWm4Tp2+FFEKq1hS+/ZKHQUb9HkIJ9NQoS5Qyb23k92kij20iVJ8"
    b"flZD6Gtpwin5mDXr4hfXFbjuDkKMH8n8KK4RLfKdnjd716IHLuZZZXeDRb8+sXIF0fOCpo4kHn+nkJ35mkssHDzba1neV4taBS1cjnwRv5NyaK8I"
    b"MlSOCoMx8KsgBtWDhQsMWqlNNvtMRkhmygQPg7XSIHYi4axWwumBRReqmE46yUXVyTj7j8/yGng+H2Pp1JfZSoZr5wUfa40KAkFDeYge5Y9H9TH3"
    b"0cbO1pKYqFvj9+PWWaxhZ6Al4zYKpmG5hvh8CuoDY2us5JfL4j2ghqEiiCSESHcTFzOG4xTS02hZIGn9UVW/xblf4ah3ZRaD8h0nlUYq/GeJ36+r"
    b"FKIXI62KZE+ieapoJD0RIuZW9un4/4RwwJ3MGcMKjEBQK5huc95KHsMfENxB0GUL0b0OmrHbnc3we98LhIN7NTaIg9//z3YKzwcZI1V7uqWbxwgT"
    b"vSkWHpTY+fZCQYE4FldIyL1sqTx7fnk6oFHNAay2PwUBilvut3WlflePV6jCZdraliPcQE4fSSM5PaFQ6KQfhbYf6nC7vt9wCGwHOuutHQG5e5nO"
    b"Fk0e4IofE4cNFOGPeFmlOmY+pIOLA+P5ZW6+ZqCE+Y8txsX8Gg6oWmjmf4EIkeeZICkhBrNMpaM+io1JOTOjt4G7hzqQr3+QwXawXDKXzp1vn05Z"
    b"Ztik/7tk5/D4b5KIP0vGLWbJxblKuHorejracOTVARJcT4FF30/GUYl2WdM23oZdmlSytUXIndA0u7KHXN+2oSMCl/ilPio7K/+RZdRvFM+fktI4"
    b"5j2oT6LNDeM/1NcsTNU32OPzpNOtw/KOj3giAP5MCiuXEmzogRUgSlWIU3XjXwAFV7caX8AGQPtgh6yUXBfhNJOv1sANVC0FnqXkpwUByYDaDPF7"
    b"bajxmcEzS8fnITRsAC1DTDO7TF4a8S8GJAEgOcDnUn83Xw4imI6ga4W5aYjmU+0EE42Aj8dwiKTY6i34YebeYo4zIz2oB4KH4WORAEXbU17Kb3+B"
    b"cs8HZDcM/GpeYtIzU5GYKG7xkK5GRpnF0RgfRvreFsSRzoLZrJSl+sr96CxjpfIUozcGBM4ieXff9F3t4AOTb4otx8jCKUvLzbDz1b0jzNJ1wep8"
    b"FcVr1jTIoXrHE0apCk787YqcflO1FUaeQsesLToEI7xwrxl1KNWuVYg6NXZfgTvzzBd4PG4kHNC3lKrQ9UfbxvLDL3rILkAr35gfckOEUEJe97Ng"
    b"A4yQJkXoIWI7Vc/D3wu8+xKqzpY7uSW72u1h0fakNqSIo6NQ4Dc3IUrymbDXCpPIfEkqv3jNXBRTkGHF9aIIKyQhSklUKtEkJyzAnMy5Q8ZvT64f"
    b"06DhwKNnwqM1ur0CkFGtxSwKyk2/ZRaoelf9cDBsfjPAJmhj44pZ9itNSLdrVsdj7on0TA6O3KtfQyr+fJ99lQEBIWUolESYaPKLdjU2RL0ySl9x"
    b"n9f2Dq9B4RpaILP85UYLkg+Kntm24NT6JcTl5I9orK4ZrYYekSk6RpnXxLGeocAvJea8K2jlMIn56hfZF8GSsbqjyE2UIzerFz889F2gL5li8ejn"
    b"aso+QAcytdNctYyCzyNauY4kpm4WeMjsdBH1FplscAfNm4LDV/QMHeovrrdX1q4qTMlYdsw0Tx2UO03LqEeNpP/d9GB5uzTwPsUTmHJHCXXe9O76"
    b"fNrj4zdyeT+7/+mB+KclnAl9vCLqTCCKJoAMdFmWs6tJdKjBEYweW7HQiGopvYV/81QVyBYQoVlHJOx5qIMnhBB7I74y9vm5FI6cjFehC6dRdznb"
    b"J+uUSl34M062PBqMCtqPbX7ySkFoD+FGzHDhasaMGD1SMRmJIM1zleQXGfICCjhjdFGZ3uDqQhofd3KUqwti5UDXQyC9VOelwwNl61x0EYe67ap1"
    b"O/5/VMzFL2evYEKKeEXFVKlLq9WJE61X7vBkSsw7lRaT1E5fUOlHhvv1ICyY2bvzZv+PN+UdO7W6s+VyC1X0R9tu52eeVI0evML6ZLiiHFiBt24x"
    b"hsC5nIRNMXZ1IpNkUmg5SK0AHBPJzOVW4SIYczG5oDXGtWRyMGl90bGMWb8nApuK32AokkbF7xKteTdt0dw0t5+0+MSFkmwxlw5P8zoezGLJq/OV"
    b"xXckxKudCYqX8eMCJ1KNVQfSrUSIbQ9ZthUF0MjO+phzah0sOoPCUE4Mtso6h1W8KAh+JReGwNKGCeyvBHbA0yp54utxYSVzlXb7Q5lbEyM5kGcu"
    b"4jRxcnS0gidFpFQXH6b9aCWU0bOoq60shW14WSf8htJdUHpPgY8miUjtBH5AsLSWuwW5Dn+gd1ihjbWeoTxavmBRdY0vslc7EMJLsTBPiNJ4uVDF"
    b"KqPmYSkf6PPK0UE9cyCMnVmgL00wdpnFD1BvpKDTd1lPr2GPKVj8AP10K7uh0brfvQnKgaHZ8OplH1crNC+Wuy6puh6zhTlTILfhrjmtK76soJgf"
    b"lkdsWTa/IFhDjqXTopoq+F82MdbM1yrbzsNSDdH+EjAtxAnvgMZTLp/71syPXC/IpYmvOgo2RWQua1SlsdCzwD35kAFS+Q09/oYCbkxYGGpukidw"
    b"kI2LcYUdUvQ5dJEQZmBI6r6n89NpMtYeOMB2xU3zEQHcoxbO6Vx/y8PJyDtCUs9/xJhnoO+U+G/++LrOOycVPPD1DtKyBlKA9ybDCC+1ZoC+xJcQ"
    b"o/pavO03ga58BcxkF5unSdYlowSHM0pzebn2NhsuKgi5nfurFoL1NPAubwBlFUoDv2l9JixiGb/4pNjU03lWE62ol3Tyb5nRAtxbXvYq0fzdxROZ"
    b"VrpKN4ZRSPmdo+b0lOdeUKVmXjSiVJRAi/iwyURtvLNaxszTGBfLFh5lfuL0Bf+fz8bY78K912eFgeknvMcfXN1COFa2lKxW7jsRX39ov1YDvtOe"
    b"OG5fbPCgKKemmtU19PPww1svPvfLLqiA8wSHukYzCdvYJcaDZx0QIPdvLFZjr2tjNPNO0euP7s7tYa8Z7kL0tnI29J9752vt1NC4ESnSYKdV55Pz"
    b"gm7n0LaUIZN7QR/5nZjSR1RKG7+DeC3NgrOdutd4Jqfn3ChiVW6CpmPMG2yp97qbOU+eldNhZSD6c/LDDBI+XRXKY9lK4qWpakFMduGOpgQfDVm6"
    b"yWr5L32j9eUs7kY4TG7BrdRAn9fsoe8KYf7/Sb8IK84y8VZaUw5z5bVbUONt1lakB03X2lyQGpFbmpr0CxJrHLTHuFvaWRsCOv6anDs7t2Gdbg2C"
    b"wP55WSrThub2ZIUlczd0RYcgGAdI282aRk8JBjQnOhP0YhUeRWFYsNgUyErrIJOLP0a+lV7DYw1TxY3S3xgla8Bkgl64HZ+tSNkdmdclE72RIfS4"
    b"an2Fi97eOCuReFluqzab6CpBClA3WRRGLHscpVdGWn/XZeSBwt76Lj5GpJwHPlIkskGx06kxIjgv6/Aa7qUMHc1kAV6R37QfV8UbeWhq5mDlppZu"
    b"DYLnI6M4turqaP2NteQxEn24m2jg6hgyw258g17ZcAG+v15DoB4uqriinVMfdvLsLKrHzYfvBs31m/WXfmYnI4hmUzoi/R66wthfTB/iBzRI0pXw"
    b"utsTeDr1M1Bpf/R5SC+rT83KxP9+vqoF9nNPKwOcicP1LJ9nzArhsn8gPkPU5t4SVt/3QbMi9+Fv+A3KP7Tj52+yPFchfFRrbpqPTNDW40tGk49J"
    b"fmM0E1/Ot/s4Mr4r5j038g/n0or0cW23tcuNYUBMhnCIZPtTzLZxy7s3cwLLBOSU7xNeE/HqeQo21Pb7ozmJmUFrtxXzHUKE/kCF5BfERwKH4GJB"
    b"aLqFzPWBStzLHKRKyFp4RQ4E8I07M/w7Gqp0NkptyI79xjp3k750qaHHEfvhwUeqnmBYR2fmXvwcIKwJaZPAiqwtGoVx7nozh+ukcV70L+Xt48jo"
    b"4aTtcxx1bJQzR9Zgc5kWTG58yG5lkJ9Lxlfcji7lVAJKlFk/5Y+mxs2PuBVr/oib4YsDaBxihVFFiBXID8p8lVjhETgAphHV7gDUShNNmnaQW9HM"
    b"zULiahp/nHfGmJQl+PFeLIT3+XLMc8fSMs4zAr7vWVmz6hiEmnFM/4s2Poh8wjR/NvQF2+1b+5JHQy5KeLh+yZojx4QN/3ggx9emjUiZ7fqbyzFp"
    b"B++tssE9tX8l6QT09JWNpP4dKdDa0SQlFZhelFfHJ4qumLg89aIHq+wUBMBOvgS0z8S6yeMy0CTHgtgQuQVRaaIQfrHemIkeYCzFK+Jhhvo7zwRf"
    b"YOrYMsdA4r2zxtWav9k13QVXTeQvwNr0VITJJMhSqozfoq/Dc4syrsn8bU+3oTv+4FtO5o7M/Mn2VqwSgULYAdvSbdjbMNafvG+u8Wrw4/+r9dkl"
    b"WAdqdM7lV52W4sVxjSOnLmtZh59PUglB6NJGMpX8Xv689PsTGmNq0Ks8/w7pEcb628b3tKkzoNg59fMNGdW0uHnRbJLl2puDHu/m/iPMXPdLrbqH"
    b"BfwESmjX/A2M9RH5cG2vHUo4Ug903DIqAnfkAQFi9qpTqhEvPuLiF4PSsN5qJIt4S71RxwH0+YoWxutT083qmPtJ+MRUEmSNtnqsiD2z0oWAZQB6"
    b"6d7+ZyG3Z+J0RiW6TjJfrQaQJaE3nLkZMLTIZwh7c5j9wVSCvIqX6/p8oUxR5WznvoI9gfAQ6G2NVZKnyU36GDDALTMlUFkaPu5oTsEVQ8oPUkan"
    b"+uJYlP90DWcmTkpIfd46vFCbpea+JYWlqaZCudqBNgZbjGjinNLuVEJLufkw8hBjhz0A0On4dtLm/8/0HUyMfCymbUq7+sqx3F7mK+Kec/GDcxyD"
    b"DC6fo0mTRh2rGo4DidJ+wgap5dJ5FBYVtUkeVfJ1dB01p6ECtTy3sf2nTyG3WG/lGGUqzMJYISSc8Vorfvi8K89VG5U9pPWbWl1qwIRVhNv7gx/a"
    b"ZtCSDmaGj06bJSLnGZh4MX6eteotPZIwAru5ZaiLwoOOfmc4zOJee8e0OjnEQGmrOrvpZlsRmUt2qGURWSVd68c0GBcM2mdgbnqJSeBIVweGDFHp"
    b"grHqSVZR33KC46j++EZyzG+tG8roJY2FJz1fFkKyIWv8U7hZ2rOgg/Fm3CilVFYDEwDQ/2FNlu72+WCQfpk/XyIT8ZQmJAKd2AdHox3S/P+1N5N7"
    b"vub4cam0hcCXsNm6/kDbSlbOAiTonYppMH4NbA4qM1pdna1hTDlZdE5Mam7XOGHjkBNl3SC2HgabYEU/BTo9lOBlY6Aw2lXF2Y/sU7ZYYJfyj2WB"
    b"T0J2QqLOZh+ANjbkv8X/zgGFS09Nn7RlcxZTg3xr9YCTTwOYgm2dstk499I39E+DRd6ZgUTM1m1h/SmPVL7rFEnTw15VLOP/ZCRaOcLDLmw018Im"
    b"5aflRCOVBgGRZ7/WVW9RboDnq3nZYDwnI/b4ejOBQGrDfgRq8Hksk1XHRIVhQykPohOx9TI+7BjEUmtptp1v7hM6j5lMo+RK7Gda96qhy6JF1mql"
    b"dOpNQ1Brg6KC33pDHHH0JCN232Q69+sOOuP7gVjXi7/xUKORGOVJIezvSPJ0idKA3t0jW7jxJSA4LbWO6s4Fvuz2kkIfZglepvbSy27Gok8zV+SE"
    b"zmWnOFF2JGmCiLx8HBcP6nfj9kVTLYm4/6fclKJycQGEKa44qGGKDW4DYnqelludFi2j0MwtjRTGq9fmjn0wXb9HUwjZ3TCbZdkfIEpJEEhcmI9f"
    b"pYk43FYywi4kHutftWkG7Q4qgsh55PvIYsm8bie/QVRUZTbFEHJHnkzrn2+AkNmHBBpFtbKJbDhJ4o3khECGsxdMFx27CGkeICoEH+HG95QJukfT"
    b"Q5OsSWkRDeoqlI6+TpJ3wDumdvz5TjX64TP1sSK3zmS7acl4e74awrXTh3l/a7H+dV3T1/qNkjgDXsRPK3C9YZbfR16pnfvJ8RkpadJn2bcxunl+"
    b"Mrz+obA7KjVaTh1fPD9rszPz21ab0L4QRV4OBH1EG6kjSPxWjasajm4J5SWc1+Mo2j5afaDkiqs7VKBMXWLwzk0yCI6pNPYghkm/nbAoltW7vbDk"
    b"TVRz5ljIIkkE91CUH93LZDYUWv9Vk2F/ornMyjTT5vO0IBw/bug++Rw6OoFa6/Tr4CC1u7vwWZJhN/nwWaE2t5flnnpmSQNnyPyH6zsDm7BIicMp"
    b"7A8N/ZKfrsFqXZ5W+BCIj0DdAPHWivuRnsngP9RC+qh+I5rSgUo167KOjN9OO+I3XGmyiHr3dgVqwUPtkgrM6R/66z8+hcy/YFy2JRWH7nRJTkXs"
    b"eoMU+LcpprdIr5rUNgxW3ViYOBIbmQO416rxBPqsSJD9xOwoEwXq1ZUDAGN+otKsxTmae0uQbW5skJirMYrqa1jPv7HNiEH6YZlrQRldXU6FwNoa"
    b"9RrR2lVuN9PP25pCzAAc0V6oJtiljBVTEu5IMZ7xwEqeUPVdzqy+0fZPpLI2crABIlMjBaMA0amOwXnIoW/21tc4p7LcJIJyBOfo46L3ojqY9RPr"
    b"j4W7qS9dfnGeFBoJHcLK4S+Ysrrvod0zduRzjy2i+pBRA7Lz3XyixvylIwFfGCL18AO587yLKaifFoYDP8Ruk9u/ijagiVCBNj/obsmu4v50EqQz"
    b"9auvWbOvvMJAR0AgaZV7PNOY8PLzviWvD79P266XpvjRUmWgfxsrfl/ChCQ0thndIzyo/syGhbz8jKJ2LZtQAuOVG29uLMNugphM5IrFWBxAuJ7+"
    b"q0DwL2x0JnWXjTJcpw1yOvnBv2zwHQyfXlWrbvj3iRjdypDMCSxKVSA57hs/Kik6xdlx2qhuXsk9QxjB9ztsZ16ydL/s/yE75p3rXdheeWS86CiU"
    b"/RqBt0FcWOF86rlPb/3Cl0FJQoM6LXjjIRXN7AOBGTbiz92M5khwO0zqhFqnlLUckWFVdnvD9hE1nkfbG3VTLXSBbZLwu95PoUSLJlLnY5SfHbgM"
    b"6nOJh1gXrk7f9m6J2dLW3mrYLss3iUDTNxmwx9eS4DxnTDWTIsevZdH5fe404s0tQoKXK0p3fWyru41YP1gLs2htu9zdZseH1HvDhwhYv6B37AH7"
    b"Elv3Vl5lM6mUwAu0lXPG9T0stQxvB2A7f5LgK6vGIOL7DeCj/RPUVp26ShQcMuLJyeLmjnle+nb5IVkCPQ6uTubf6lXfsOTlIqrHRS1MvcXGsLo3"
    b"SR07lKm8uoNJHDXH/GvEHeTXQNo5taPGSQzXCL0YXvAxZaQMZqAutJwAxtw4yoDTof9jlOLbTLtotuexBU/RdqMXOcGSS/qFxZUrWIAariam/4jp"
    b"Odqs5HhHycW/gT+bXak/RAEaxHwX/sQli0X5JTx8Cw12IEW5rduRPm58EEIXLNdgpz30Djg1WPfhQrWqJ71F5acsxWw8dVaUR8PgTtacBLe8V/IG"
    b"z5NTlQheAmynl8HK8h/WGiUK91pt7nxtKqcr7Wm97UrmY/kHg8PcUpjg2XTD56kxkbpGEJREzVrrOF5UAzRyoItvaGzd5xvv9JH0MbeJA9+OtuRH"
    b"mpDcKtH3OREGtK1E5PmT63UJKhuQ49wYTP+ht3hD+q69oDZRyCfwlHjx1qQY39vvcYPQ6AA8ta7TMU9B1lcRXpptcROClYJeNZU7bR6puIdkSNZP"
    b"+LIeouIj/ZKHwxJxA4qeO2sqGl+E5ssvQpVGOGEqiWTSkdrsCRJ3grmaJGs/y+Gx0Rx8Dd78elzhSOYqF+vqGvu9aW1dI95rs922LfpFd298StXy"
    b"mx/30rX6VZz4JcJ213gzUDWIDXqdu84kDWqRRNrtcK/zKaP1aeuNnjcB/0jR7GGQN1Ak60byZeh7yBHfpIgCbfMD32mMbhpFiaBLPFPL/mHBh7pN"
    b"rJhPz2amYLub362Iyajxfcv+7Pa13yeVa/xeiHrG3nSju6fJC4Tn+Q6JTRLAu5fTCDB2bzKeugPLR2YGeaz7IQ7nSHk+WI0uAqWs+t2Uwlq2rH+I"
    b"SoWUT8Xpw9qCP0dsE0qP5kvlQ0WVmH5GM3+rtfTAzGfqd7Rj4jyMJktk1tmV0u7M3ELNUMFTk4GyrHsVtQ+6d1WEfibOmHDJTBDH6vrQxtvPIvI2"
    b"xrHqdcHv2OILi5DNwwqvfPza3+fQ7T0+9DEAeXT2dylUaLkAs2jSORwWVS3KCttTa6RjTmxzFIv2i15LfJGJ2a+qIANF8dVgibRyg/1GsEmhvR4V"
    b"wONuQcx5ekmJAdeexk7F8+T2H2ZmZLRePRD8QNqc7xxlf6poiYJWSveLm1GPsZcJZAU+1W6+GNVsL2d1avsc01xdb8wc+DiDZE58wfut7DY2qRBe"
    b"kcGWFX4ZiVKByivIeAmou43eVN/33bblazqhtb2KKbzppus+5QVg/tc4RqDxW6PZA/88wp69qCN8FrBIsQqWM46NV14ve2dJZ1EUeUwhOk7LqyOZ"
    b"X54vrmtB/F2WetaLGPzRWgCanxF88EPsDewOllgVx6MKNol7GF8o8uKg4+EbFdNLCnbnlEeAhOzzWLP+4+YTgxkOfGKyYbFm1d2ynvof4CEfAYJy"
    b"+Kvj2j2V8yzwIuzKIdVipHBQqv0l4xmHaB5MaFD2MYgkRFDdNYgSfnuzLCMn/yj5bHsMhgIOLde9qylRfDaWzJfot68gFlKVXMiW/OJT6F0/vezI"
    b"PMI+jJEG8qyGndUBiBzsT38dzAeh0Sw9oRaLS2aOk+89apOLaksAJq6d/2CvL/QMBNphQz6GKZELd6o7oE0W2iFkaH3rP+LetLl1JDsU/H5/BUs1"
    b"XZKaGwACXKSrW0OK+yqK4lpznwMkQBIiCJAAuOoqom0/P8+EPfazwxNvwhO2n+dNvC/zpb2U3e62uyP8C+79C/4lczITAAEQlFTtnpm6JQlLLidP"
    b"nj1PJqYpeS9Hhc721oiCalGp6uAebOj+9P6xs1l12cZCb3bApCv1JnfjlqLEH5ZFpjbtVIp36+xKX227BXVXWeSW3VW33Gb0QbY5yFYL08qodFse"
    b"3GsZPdaZgTO9qt1z3Ua0y643YOoEu63t3V2FXnLjxG7Xag/2epDZTGatx3X8bjNvxVvtjpAWwCS7n86yNNvk80K1uE0sy7kRqxS0uswUSqNKMR5X"
    b"x8qkt6LvVw0qk6OFIT1Mybdc6rao7ocy3541bhu0VBq0dS3b6uW10nr9CNbLeNXM7Jqpklpds9VdYd9ID41hs9hTHoO1hl6/Xe95IR+Mt9e9eq2S"
    b"nDXpXsEoxqNaO3+XjxpU5o6K9rjevtKWuxS/b4ObsFi2B51tfpTpd2JaYU53Mr1CQwIOqczL+wRfiM257GQxWXDDZSufLAZjmeS6m8rHx/XSctls"
    b"bwGw6aBT4Dft+CxZjxm9ZKxJ3VUGGUpJNOh5mmop+dy6cR8T491ZpbHoFxsT/oEDMVrfpvfJXUsXcjQbfZg0g9Hqqp8V9XFVbWV6Bp0e5YxsppG/"
    b"F2/p8WiVi/cf94+1zsPD/aBX4AdyY6ro6iQaS1UGUTDVlFH1tn8PHH7XqI2EyoRmurvieNa5yxaambRK9YuznlwebVEibbtgaO3bzngdjQeLo74g"
    b"MvkaOxgWVkxy/Dgb1Ol9uTFYsLLCcPWkwlNGejzad5LbzfpxprLtFJ+W5Wq8Upkv78GQ6NXLck4dsNmF1qCmmdR+mR+z65gh3XdazUG3PuHn9HRw"
    b"151v63KxNX3crgx63hn0V5SUWy/ScjG3LDFL5q5aGQbHTe4hx2rZWrO+GuTpeXctdmLTVH5535wK7dR0wt8ul/P73Wb+mMs0K/POvt6oxvl19D49"
    b"3K6ny73RXT/G7qNK7aFWjQ6lu0G7rdCZar553xk2cp2+3qoNW4VkpcuySj3Ve0ze3gZXtSLdCaY74wcDhBVFdTP0bqNumPvRqPLYmjHZjqS175iJ"
    b"AGZhPzvNt3dssJKMJmqDR6NYrS2DCa1Vzz3ocu4xMysIWj4fTXSLtWK937jbZNlpS6rOyr273qTVLg+AStP0ZLAqaqOhxC0S8V5ciAYT94PpQpg2"
    b"Yv0GRUf3hSq3lalG5aGRX9Y76aYozFt7INncKKVNuNZmxgZXmUVN3NaH6z3D31YKeuH2rhsbD7qj0iNIaX4vKFX9bt3WBnJulxB3HGvUjEFpKG/q"
    b"/CDYF8Cqjy+jqq6WOzV6HOzd9/IFqbCeLwrj+rLRrJVK08G2kqC3W4WjB2OqtMgO2NVkWc0WuNls3h3GM4tOSUvQ81i9l7wf7h/qjU1UoYzZqPOY"
    b"LzW526FcLHS69225GdOXxX6Mj3NGIrOZdyoPbS1RT+Y78uKeH1WmTS4Y3CdbpSibG3XXDVpXKYXPLzt67E68nyzvHum2xOl0X2emfKE5jCmlXnWX"
    b"50t5Rmcz0Q7bbudBEkmz6HT3uChVBGE9yNxlWgmtK5QYnRMWrWp3rhVW8+FiJ/UL/cZwOVASTGxbaWXvbgdJgWkrmVU6kZCUVnSR10Gcs0Odnj4W"
    b"yo07rVgfGINiJs+1C+NELDZaTPKru4lYiK+G+/vVshYTo7mHSb/frHUoY95O08lSY2nwzdVDr1tbPTZmq20rtxqO7+4UYI2EmNrt9SnYjnpVrkZ7"
    b"M1EzwGS+VefzFV1tJlimH+Mm3XVxOtF4aaZ3dpvHoHArs02B7VUHvcFuOS83F7TBLHNqOfbApuJzbUMPpObjjo1Hd6tOTa9Pto/ScNGN0+vMY84Q"
    b"SqzeprfKOLHOaI36Y7OTmsZTq+D9kMp3anJs+sDF62qNrzbjaq3WHAvZQa5D9+h0O5/Vu/2JMQmWkw/csMM2i8ycehixIyk5jjUWhcfHXCXXBQd2"
    b"kNMqUYbuje4a6fEDy99qvfw8H98N46BbFh32vrKcFbLVdSeXzhSkuSxyfUbXds3HRrs91Da5cXsx3daGnW29tVgvC4NeSotvOmNtIG3r7OCxQrf2"
    b"6OMJyV5+o+fTZT230popUaBXQ2abl2Zsk13VeW6tZQoTtTCJzab3OxBoKqvv9V0lF9fmWz4ppWpqcio11aEwjO8bbXadXw0yq8G8GJPTw4Gama2q"
    b"cjd3q6ZqY0p41IW13mCZ+nLQmccyy7Ka7LWN2mytjLKV29m6u44mjV29x+4HdX7J5SuMWFqWOmlFUyoKOA2akKzS80y+8jjIbVuTfjZTzRrxbmLM"
    b"VrjZaLLhjOn8trd/VKKZuRqb3+4awYQSj44yM36+fHxQEmqs31skgjGKm2nA7Kulrt3uQFWUSvx+Uc4oj6k8M8+lm53CtjEXlXZPkWupBhtPMvls"
    b"psuV5WJDvF3n97S0utsGS/FZNW90JqzQeNg9JnKVbk6YbvhsVFfbCUGpGPt9Sts9lDl5Nk8YE2mWUrO3mVx/Nm/d1le5WWxTzw2HfLCklzpTprLN"
    b"6qCg6FI9JwqPreVDbD6tltvNXjEHU9q4Q+svy1Gx06xV96A2Mr3iMiUHm3qfjo8z+QFVW1Yby3xOk0cFdVjKCplGK91jV1ImsSjp3aQ+mQOHd4NT"
    b"qjrWGky6Wr4f3NX0obZaTMcFuZCaNSVGmsYHKhVv7fpDOROLT7uznMRLtc4m+Zifsomg0eg09MdFclbLluuDu2xjGud6LZWik/xsuyyIuW2sF51v"
    b"NLk/VNSiNp01+6tJkV3vo+KyOTMGuvyYXqTWmexczrW2hVp7xzSa06asVJvbKR1/SMQey0LvMSGttHKjPFo0HvLVrZ7cNIrTDlO5rQjd+Z2+qTTj"
    b"MqO3O0uhl9zIBWaS6wlZ6c7IPjwO+J6SzTcK6nxCdUo56bFbH2azmXgLfUQ4MwlSpWqq/yivJw+jpJbMNXJBcTWm+vG+kNnUZ3cwL3ex4HSQSlXT"
    b"bDIfXz7O64/VHZ9aPpYKCjNv9esruZ0us3Q92d7PqosqL1cKKZa6q7Ua5btiLqFEZS6jDRfpnKqXlnxqWH2AyXzcb5qzxN0dhdYi82mjMh7dG6D8"
    b"R4x6G1X7gtJvUuvBep/ojdUCHVy2UlsNyGDRjYrtxKY615Zanw9WmwKvdvuzx1p8ln1sD7PLWXUv68J9dDailowga8vxHR+nMnzuLi+ww2JwonTl"
    b"rD6J0v1pMlguj4PxzDrXYZqNQqlbasC0lIXkOgbj4talcSKopti2MJkVNttoNwV+5KTfloRyodsZLBMVXVtLd21lO261151kPP84zie0Woy6z/a0"
    b"cWmu8q3CJic09EKmUu4Z0Z60UrRBjmXaoDZ58bayShRSO6Uwu79tVUqxHhiyQonq8grTb9ViDwswNvglpQ/ytwbTi9WDj+vbBict+0pruJmKTC2Y"
    b"rvTp0lQYLIfdFCv1+U0qec9vWXW3b90v00rtUcsXymKhsr7dN1u1ROtxGSxUH4PqrsrMjYa8msrlVTzH7ctyVJGkvpzhhXZHeSzflhUhvUzd3TO3"
    b"yXZDLm3arVls28rH2eVtUmty4xI3axVio36Cvo0P72/5u14+GacaBr9ZjKPzx4wg5iv93TgY1GiuPygI805K2Oe4XDMxTCuFLJemhZoWp5mYHpQm"
    b"7TtWApHRLU7Hc/puNTRuufFuo99OJvtVtSovt8PqOsgm6rHWuDy93TzuNm1Wi87UIWizyu62sOzMB426lFzHUyV+tZYH8VY+LWbmc77zcFevrPps"
    b"vhmfLkpJlhskZ4tWelWrx8vZh+4y9VDr9OtpcZTRe/Vhf78PNqO7xuwu2E0MMo/bVPo+rReN2Zq90zL94agySu5HyeEquW4kksFNT0/M871hEvGd"
    b"IoFCrfZYjSrmJo+L++GgJw02+2RRHufoB5beF3WjP5row0lfaukdTpp12ms12Rq16J2QegjKW6WdvVObs7YUfbyPjeUsv86vS/eV+mR6n1xLwVE3"
    b"Kbbi+XlqsNa2FTo/zpeMuyqbbOglY9ZhosFCaR6vV5R9iy6u724XbWW2m1Hl4TKRZ6sPg0k7V1NTVGyQL3Wb4mOnp9W5jCI3G01j1jViXTkYnJVv"
    b"c8tlud/Z9PlbZRssT4t30YfYJJWv5dvT9rCWWqw6GnjjveZ40FzJlW1+WC0w88RmMJmwdGO1jTVnmWQqD4pEEJjhOrbcDRvFGZdhu40W0EFuk17L"
    b"/U6rPuaMBlUZdQqAkvZi3R4ueSpW3j+2uKDIFauF3HxdHdcad3lqdbtuKENNFxq1UvV20ZEL0nQlibfBTmZS2fQSu+0sWF3P7kBDNiuVaYkXtHqb"
    b"X9QT2haEePxh1QYg4pONqqSyzXZ6Qk1WzU6TEh66E3D1F7O81lNLRUVlOSUjR5fd3rwVo6N8MltCB1QnU9silewl5MRwMIqN5g+DaElZ9m5LvFFt"
    b"Zx9v53VufCez8/I0yKXFXqEXG8/TqdJtX0hF23RJWAxqYBfcyZ0S2B5TRpPou0x5oNUXy3GDSuqJ4oM+pleNu13pYZyK3w2ZibKcL2b9wqqz5OMZ"
    b"qvEw2uaXfDe/3ObbqViytDCyfZWlprVboa8+dnKdzrbxUF6q+UGwOh1zPLNc9Cpa8O6+/Ti9n8Yas4LWpfcVjelM13qNuWeLbVnrTuhWha9Xuvm1"
    b"PFbku956mt03OCUnVJq5RG1TKbKD4INeMKasmq8Uy8vJXq2MFJUOMrNYMLYdGMPdnM8aj8FxIsdodbr20G/lOtltUtvvH+Midc/olWqXf2jz+iae"
    b"bd0XEg+3azC+c6PxqNxvyqtCkTXYlZHkOlutgD6fIpc7SYWr3m97ojFabJl8ctdZzR+bM+0+JldA1O0nC3o0GuZatxOKLdY5cJPj2919dTqdrdTK"
    b"MG3kGoXZDp3jycc202FwVmLA7Wsx6kaVeaVaigar1dZu1S7rlWwwkwlO6N58MzZG7bTcrhvGkJFZrR6fTarCsCc+jLVy9bFCReN6c2XcbSixB8K2"
    b"1Z5VE82HejOxACcqNZ7V7yeD6DJauK/d7sZ3u2VtMmMXQmu8pJuGlqWEpjHo5dL7jM6WW2p2WdqL95Q+LXd3i8TtPrcTy4VUtqj3hdiUWbMiR83l"
    b"Zko2eq3gsKDPpqqgMQJfukumK23pMdZ7SDfbnWa/k208RBfZZnWb0fW0IaWV9EhuU619srGLlvqVsZ57YO5RJlsyNgDOyJekRnKRKN12Zr3aYCaP"
    b"Ujybz45Wne4qJyYnmeW9URyA5dSYzGOJld6WUultoRzlVOVB7sS31fEdW78tU9FdK5mq9YbaflzoBpuxym5mVAaZwb72MO/esXtqna7mO5PeqPTQ"
    b"zDIDYUI9FhfinOnGlMKjNjIEcVROJ3LSfk73pMRQH8Sz9HiUXBnVu8Ra2ralNotOyWkL65qyyT2uunuUKdbvju+kLBhVUa7R6MeXPJ1h11m6TPFU"
    b"d8VVxTWVzaVyKpVot/tixygMh/PbRqVfr8/kASjoYb4fv00WU1QyO5wMWx06W76LlYT87bJOl2P1klHdtdTdsFiTGwNWL0yn0y36rGUm32Bn6fyy"
    b"wE8X9f7KqE3UyW2n1dB7wUVyMa2lu2qsC0KjoEk58W50F0zku/1tlCuno7E0syrW4rnZpD5fPLZ2tYfKbVrfFnf0PqbWb0v7WhZc0n2JqvV3sXqx"
    b"nFxmZkHNaJczs+1Wfuje5nb5wqBc0+9XdLapBlesscp3jYW2G+STa/FuXeRmcbDx5vFViYnmdnG6tBvL+1yKnhid2iK4TMoGy1R2Ri2d4bSiwSQb"
    b"2/14e1/K5+bBB7m3302rvXQ73ZxWk2KcWtRr62YfxE5Grd9FG4t9a5xezwvTdmfPLLcJLb4f7FabVqrUq9QaPXSidlYX11wu2VPpujGOr6fldHYi"
    b"M427arBf1aK7gpgS+A3ImF46NZk0S610Kih2RvqW6tLiKp3cR8eN6FZulBoxqp4siE39ltnfD0bb25WyMkZMuqfEucdUrl+9m+liccfw811dm80e"
    b"c53Z/aDTEcdap5Fvdjb3D0tQ5x12VxhNN8PiJrEc6FU6WF8OGSpLxfl1dVHLLOMVZTpM5oezbifZriaH8x0vZitaOXO/nWQZboc2LQ+WVPGhGKvI"
    b"d7l9b9vq7fLT1KYVbdCP6mMh2ht37hI1VppVagy1prPjIPs4yuYaI3AP+PV2lhXVSre05WaJ4mzKzbI8NZwuqPv7xnS5MYLMallK3Y1WLJfOJ7nq"
    b"YisPpwJ1x2RSnXSipumVotGexenpdtoDPhw8iJT2mBju9vu73qoNbtaabz3c8WjbciUuxx8Hyv5hUuqVmXJWK45Hvcd4NZgFw5DPzI1ydhl/aMf1"
    b"LDVa3a1yla1OpcrV9bg63ylNepbeFTsJGijM2DL8tDjIVfnybi1UsvpyHtTY+axQTEujjDgfxVsMV+yLzYfCVhNXo0ZTpig2t6oNH+4zE2qjNaZr"
    b"OdNbNNKTaquY3naKxaxUrOSaXH6udIubbWvcTN3l2GKmE0zdTanedNxS1oVOR79Pq8p+k81Jo/LisbniJ32qP6t1q+Veq9cVhsUq2LnzXUW+VWur"
    b"RXly90jfZloJoSXNpLVWyjQb4H2XgGXKw9vZsq+XWmtOEvgUirD1md22EFO2mfIwa4wNOrivjHYDjmM3g35xuFpMOozBLngD7IkimJylKXcrL6Zd"
    b"vZ/Q1d54kOJH8xzfkh/peTAmV4NqN2NIiViVNjp7+lGRZLVrzO8L+dtFt7HI72S+O9WZRL6aTa43CU5YjtYFPVjNr5Ll1EN1u+wta1GFZTJLnt3y"
    b"+2y1pg1ztAjq/37xMJqWyvvmulRM3W8WAmN07lNaczPP3uerFTBYukNZWtzpnALul8YN9MdNjJ/k68qWz42NW2WyLPX4Ujc5vC/ISU5JscFijB/n"
    b"9uNyv6JWmfJkUtot68UCzy63D/kY86AJSjUKjnE2l18+KBO1vRXz6fttkB+lZ3ecWHgsTUrSfaGTq+U6tfJtK98q5MuV5W45o/h6Ro31F416OaNx"
    b"M2m2n2UqtWa5GyzdtzpLqj3p9kbzeWOvUOXBeMplC63x7bzZlGYt7b5VfZgtctV4p1VedVqlQUfKVRr97e0GUL6oL5f3PL+878aX92JheX8/By27"
    b"H5U3o2J5uurJbHA8yWeqHZXmB8KU4oTVGsQNPx5Parl24aGsbwsSoHEzqDPFllyQpzVmWJ8Px9XJrH3file6YKxJnfZ2tFks6MJ+mFplY8lgvZLc"
    b"9fvN28cSlYnfNnO7eq1xL91v6H6mP2tV6g8PVfa2P86U6vGHZVpdVOL5Yr+VlzP5QWwmUXKu1C9o24wcXPbXsUmhPq03b5vakDGik239obBT58sW"
    b"czcqo0DV/UBstft0pX07a1Qqtf2sUMg95peb4YSbVWILZcCUwGVapdX2ZNdIq41WsdKsTkqjdqucn9+NlPJtM5lVy+VROb/MPdyzU6lDbTZcvZXp"
    b"9jpiLxGMNuOj+/l91TCofU64TVY33DjfD+ai7XHicRPd3E2KLSU4pdOskuzWUvpm0FmO1V0aXJO50R6VptNyfFVNT1tSSW5Vp7NhZ9QcFMdlpT0p"
    b"qIu5ZnSlfIYFDbxdJ1tKTetsRUFJdhqDRGveiAIGh6vprtFdN6oSJwcbm9tuVJoGE/GxMeSk6v10NMsnaJXNK5vuhmqX1ZGUfFjvC43ygxAtzqWZ"
    b"/uavWrDoqxYcgz4rQd8mqTD8SuPPT9DoExZMNkeFmSz+6kQ6zlLhdDyFv0CRY3Jh+JV/fvcu+uNAFX1QIrDgZdEwRB11GjCmYmAzVWX4LSmCugkF"
    b"JGUkrwRJmQQEiZfViR7gFQGe8iNDWouBkaoYmirrkcCPo++uNFU1nt7BQ1nVwvpoKs7FK1WRdwEZdXXNj0aiYoTx66s1r12Ew+TR5fW7QDi84Bei"
    b"dvX1eDy+DoeHhmKIW8O63fCacvV1IsElmLh5O5zAy+GYE3lcW1JmV18zSSYeY6CAro6hbhzYJC7A7XxliALcp+JcgoV7WVLEq6+FsTASObgd41uR"
    b"F5OiiBvDbSfG8TGPQOE13BM/HsGdISkIqtiYHiNIBHUE/YqiKIxj+BZeCkkhJlK4ITI+gJzi2CSChDxgrr7mBJZNpBAs/JqAMxzxSYHDZRBucauJ"
    b"MXqgqRvoMjnmxkOCKU2a89ru6ms2ztIswg/gGsER5zgGD1BS9IU4MmBksgwNCSI/JmjSRzBdctiYruZD6JKDQVGoPpnHsCgAgX2d4pJCakzKT3mg"
    b"gysqwCQW20AiDr/CMQZ+fx1LxWIsx3EhKsDBPZ1Er1L4TSJGx4QYgnwlXYX5xUIWw/pON8R5KANjndX4UQvf5qHb0OHbJ3ApTlQx0C6dhXRe0cO6"
    b"qEljjHQDmoDGHAVwlRBpFl45K6CPn1zRAGuUjrBMgJDaSro0v62yU4DOdUm/UlRFvHaSI8B2eT3kR7OJpq4UwXw6nFy+eybU/R36uIo5iTcTTRSV"
    b"j08H6qMYkUnZ1MeO4yw3PFAfl4zzccamvhEP9OegPhpmKWFTnzgG+ovZ1AczP07a1CfGx4w4tKkPqFjEdIypb0QJw5Hoor4YC/Q3dFIfk+REduSk"
    b"vlR8KPBDB/UJrDgURJv6aKA/1k19jBhPceyB+mLDBM3xR9QnjMe0mPShvhQ75Hn+iPridFJM8L4YV7EEdKA8FmOS9PjA8CMuySYOKE/E4jQXs1EO"
    b"ZnhiFLdRPo7Bg/GB4YVxXBzbKB8Dw3MHhh+K8N5G+RhAFGyUi7xADeMulKeANbCoslGepFiOFpwoF+J8IjF2oHzMi/QoYaMcSEAcu1EOAoxm6APK"
    b"UymOZ45RPh4BSHEflAsMP8RyyI3yYSyRYke+KB/KK9FN46PY8EDjIjdOcA4aj8eTSepA42NBxCg1aTwmjsbxA8IpkLAjG+EgbcfjA40n4LWDxscg"
    b"wpIWwodjRJ0uhLOJuJAaOREei3NC0iVhU8IQ/nfSeBy6GdoIjwGNi26Ex0bxWFI8IJyNx4eppA+NgwIY+dG4OCRC3UPjySQ/pADhP34aqtuwLu1B"
    b"xV4NVU0QtTA8eZ4aczk0VIXdE8AxkZQr6nouKeGNJBhT83pqfxHqR9fhjTicSQANFnBzmMQpapBXDNDaEq+LwjNuzCHbNB5p9PAE/QWEXYgyGNm6"
    b"GOCNQJL7UYDmfhT6WmRgYOMAFTKA8fQFr0HBAMf96DL0Qm30gSqoC1pwKMa9deNQF2nalDh+fjdcGYaqhCRlsTJC+mqOUI4/i3UlKVOQ5IYpnM27"
    b"Z7O8VXK00nR4u1AlpArMt08EiYAjx1iRoDffXwmSzg9lUbCqC+KYX8lW41djdbTSw2tJl6CQ1ZXnKQbY88zQ3A+e1JWBqQ4pS12VJSHgNnnM92Gw"
    b"8XTRQMWe9fXkyfqm11AGur8ey+KWQD+lQ1MmNI2FFqGxNFlpok0YXrRYtGDwi/AUSAQbX6bV5ZgLC1+GuhpNMUfA6Oe8Ii1WMo9ujhCmLviRZOyu"
    b"ImzyGdmj7qlS16I2ltVNeKPxC6C83Qaei88RNIQnPA76OaJrTwtVl3Bf/BDQAmLjGlgJEMCvDPWa0De92F5b1A2XVstXU0kQROV6BKQG1iIUxDUv"
    b"OOpHl9ebqWSAlQEgou+mIRie331HKny0kYow+ZU0X6iaAazxHJFGT2aPSUeX6BqzNbYPdGDbmXgF1IKwdovQaD4zuZGOxDnrCZrREQwfk53z4SMQ"
    b"KXkKSNjNh2Az+2DCYm8TEso79OfIECZQAG9AMQFnUgfA0fXzu4gO9CU+HaTDenp9uBHgziE8qGsLNRNNEq7RrzDYU/AEkAlCUb+CwnN+e0GF6LF2"
    b"GcCT9LjSDWm8CwPC5/oVomZRuwYxM1HcjyaACBpN4IIXkAtxNZL5+eKCBlIPsZHkehri2MX2MmA+juPHzHoTSlCHxzAZITqSgMIMegrjI66JOX4A"
    b"7wJJwBDNsOi9NVT7eSKJ+rCHiQjxlCSlMLuFBUkTCTcAz6zmyhH9+RmI16bYoT3cjubeehlGwnKlXzFgL19jsU+Ma1KS3KABgjp8csH7Em4d8McZ"
    b"B67BYmdwN6ZKAVaeH0E3JtAdjYfXLh2i510EcTvIlpmJ9FjsQHQx2u7lTYNH9OqiObgaie7BHQGETIJLl6WOzA/Lnpf24hWNQMKerIaFAEJBGIGG"
    b"ZaxF/65PKSaszyiSjy1KBqB5BIMFf0Xh5+b3GUnjcW9DEfqoswjFcOLc1UM8wT1HgHh0IKZQxFChB9IqjEECARRWVnOQnaMrgx+C0NXQvW7XcAKA"
    b"ptLVMkPZMx1Djtmrk+CPUvfcoGH6yNEIcP1U1bzwHJd0zRC2CC+fI7jTEMLqKQqKvU4SZjNPP4DQQCscjxrHGC4PTGK2G3BogrhDE8D1sw25u3ma"
    b"eg3lfnEO/2mw+wgcy3fOId85BA6pPUVCKRQxVTS+ezpqnJi5NmKcAJk2sR+UDBayKoz4SDYCB7kEk7+8xLIp5ZBFDIjgAIOjBHGsogx1cVrC4UZF"
    b"UJ+WnkGmM7LxMamFh6KxAb+b9IIm6yCoIuJOHILWejqmQ6eooLzMlKA83B3zcneEZoC3UUQqjE0oFKG7Wi2AmEZgXCOlq660kfgmsY3MC09L2NDw"
    b"dgn+oiVPCNz0sRB4Njt2EjDrIGB07UOHUE3m9akfnmwjL8HAsKbgRyLUvE0fIcQSqzQMM4zECZitDrFBNDoihBATYUHRx7Bu9kjW2LFo5bwj52Dk"
    b"FmwBqw/zW7oWY5GQEYx1BCxh2COQFNzfqYF4ic58fDAZGMqtdfG9RelIEnDHyoLzEbQvTSxnaqaX9MTbtaSfSHcoo4NEf1GcOYfMOpnbUj/+shaI"
    b"CGxpQCEYFaGIvuEN8KR1Nz2ZXPFslvx3ThVq7QWAfoix4rJeUYDTa3LFUu6ZjHlmkmO510SLZTj4zRLBxwva6Xi2rUrQhnHxHaKf8EITdV0Ubgxt"
    b"JX68PKUsQG6+qCnsifRpNHT61dt00/FsvKSfnMYzEfwnu8e489VxL9UhEuMUAZ1QmUCx4NM/veBQEf3o9aksqYjcIoaLsD8KxSjsymCZiqSJk/Z1"
    b"g9cMSxm7FLTDq3mOyJJujHgNDC8zUAX2m9Pt+U0wR9LtxoDHQaRf4OsYywxZhuKO/VcLricyJl2UxzAkTQSp8AbTAuQWCkWQENsT+QNyJTxZIZYi"
    b"IQQ/1Nhg4BLozozSDcUpv5ZgNpEM4SXl+tAmwRSKozkeuhgD4STgknVO8K6urECMXT0UEUToRUahOJ/XJo8nDiyeQELx5TZJoPGVlkmhY4L29U5f"
    b"MGwtkY5BskQSij+aTVgyjbrGJcKEJa7G0lYUiM2Dp/1KFseGR2yCmiYxVrNZliHPZHUEisrETII808S5alj9JznroSyCLWZDZZYFfrGL0rjRd8b0"
    b"EHoBDTKa7a6RuUJd78OSIgD1MKd0qyX1PZSPw1ABKoAcThfDePTrCQfW1BVsivLRDTTSDQenPkUGEDCDd57yVizu0K/1xKuEnB37BlvtPtG6H+Wd"
    b"vGcbBFO++4ppXEkQR6qGA4pXgE5RQ5CQN/atFQNFZGA3DJatZqAwrWd97qjE1RU/NjAIxAw4OzPjaA7XiXO4mKZVQQKsJqETInfF+EySNgVmAJCG"
    b"9D/+DeiwTXd8haR7/4JGUStNRQR3EaZjnCBOLi17GCENG8Re6IFx9ZE1BN9mw4yjXRa3ipWXiAzgJxcFJSk/F9yYkhUdY3oDlAp2nywKH0OOp/wa"
    b"RAdi2I9Pjnk2Pe93hvDkNIFSb4wqWZhHtiJQCPAZL5stz0EZyOKzgaRVwNCuwBcxgPklWQgYlo9vNU4BAHjpwh2uv17piO6B50cGcZ8soed9YdZH"
    b"/WBSxYZRxJzqyw+oQz9TyG8tTBHVjwGrNauJp0PuQYx1JBeIwkjkD51bxd0dht3UfVhSuvRZl3bi5VgTPaOcjjZiqQUoMgPncoxXsgyUs0HLMmON"
    b"xPh5OZC9K0UC6cBCF1eCGgZUzdHajKoAmIGNuoJpgPkO8AGidHFux9GobQkKcpdHppwtPanjQYNFhUT7SEQqbCgChYtOdj21JECBTEUGt9VymL42"
    b"F3vC4hrqmiv4R/PnQqRj/n0XaCzhEya6AZUlk2529fFkTYu8hMPobE5xSUwrhoWLIcveioI5XHWkmq7/fY7P8ZT4890BjgBeyTq5JENdO1S8c7nR"
    b"XpO0ogUgd1yLcfaU0Ue9nVqA85va5whoWUt5O+wifP1qFNm0YbDIdson51LsUdTwBcfxeAkNgef0zhxRTXztWidiIrFjZOB7UQjigfp4X/i9T9zQ"
    b"fO4satmgp/B9so+XIsTHzblYgbT5ayx1vouAWMJhdveCp3etBXOR/ZCsMku6X+zZYWuxRxEYhntLvJ5Lckdil6ja3zikVywFso1GkS2UpOTIUfIx"
    b"AVHs0SdU5wi1YWMZ+sYy6EjyOHqM4f5iL/bHMBZeXow/+YQeTAgCEdCxyCokiVg07tOZh+W3ToAM9ZX+1tgP8o39lytcgbVI0huQ4Sg/wEnnTlZ2"
    b"GI809jBIEaIaZiDcLFvq44nwwlH5Oa+seE9xlMjoV9bUmx9Dx694ZPZ9fIvdF5mrQwml3rkxa4bK5wtjZ6srpH0C2PN7LdD7QtAtddrFsfkSGN8R"
    b"kOC3riyWtwQADn7u08ll3H+fu48CxnMgKMOyIzyYIxBg49sO+yInifxCY3QUCdhrEj8Usa7VDpBCOCeYcFQccTJ1JDmcEdn4D1uV5Y5XT0EO+Iod"
    b"1+imjCOGzNDHcpfxkS+xo3VSjrNMCuxturpYhJA0EQOLJ+9qr6snNunD1++stVT9kEZ1bCWdMMfxqv7hlTTnJ+JR1tRI0kayGCI1BNW4DCCR48p5"
    b"Qm6hsyF7BFga22Y9UionXCk3mXFv4FIzBg4SWUGJOk5Oefs63gti9zcdW0fUHGDNALsJdUCfg3h98qyT+OhBr6q36g8Jt4DIx7wJ3EJ7c4FfVHD+"
    b"FoPdOlojFRwMyRCG5E7rVspe29c/eGL6fnyG+4kY6IOxxtPLkXlJGauYgg4iibVFEl7FtksELE3rDk49Yy6z2ATPB7hf9gShxG7Hkrc1iUk/WiDZ"
    b"+W4tjxXdtbdLFNxDFPfkMGWcTIHv/VjiUDVgpb29kSWuUQTaTPnA3qONMMYc8gtpF1zK13rwwnKIwBI5pofR4r5jYYsoErva6cVbZyFjA5A/OeNJ"
    b"SL09m8+xxCGCzY4iBSI0pz+bMHynLkTlo9mMY1kgIm4XPPhqQsCr9wLOpnFUygxC0UkKR6HwipCITJMjuvEg0SOrn+2KAcF4A4ebrSdx4zFzpdCs"
    b"LxxE+7Fh7WTGUwmKQ5lXZuZM2eyDbCHMPtcv5xLEsEmDcpSf7DwE2z02cx6SbxTYR/lczpVliwEDKdPKOOY7BMUPE8GcdwUH1UI/KPkc/mO4AI4E"
    b"oAQHHFED8go703gYRxoP8+tkdv1wvZHyX/V0wxc4ndoJRU2J4dSKb0xrYRz1A8i7VyZPrzmeHkvHUR/4Di3czNUx2jj1IsvEOL9Bm2nqVh6QM2GH"
    b"pf7d8SQ7p8O1As79MMvyKNsGLYm/aMmd9NXt8fqszJIXbp1j7iHzXdW2KthtehbZ7eeOoLEdSbn8DaZaWVN3On1CE8dYNTszmCK+BjtOGPKRV2/N"
    b"SvJLQYDecQKQj1vsJ4Ms22Ukq7ooPOH1b7S5gnaLBt8UYsxgFF62w7U/HGXDsY4AG772zW0itQOu1CMGC2qyh/FoSemwvnZ9yCpmESihES+PUCLx"
    b"ehMIB5CIu0TayHZbkxzKp3beowRrt//5m7CVUy9lDJNRXV2hjgRNXThpyeGIXFvvw2aGyFBeaRdoSOBv4Sbemngcf+MSkMu0wsrUKaAYP/pBqccO"
    b"cAJm3qcZQXWIcgaLclLQm6577Idy/o4sri0pCphmTsXveuPxcd8or3x8XMqyCzhsxmD4gbTHkjYPmyohFJlKiuF1dH0EvyauJXGDTNknrz1rWWIs"
    b"7sUlv6m3OJsOao4xXmJ29hyQpSf3IvFbaMK76u9qz7ESaO/jcRUhLqE7EPuygUa7cxIZT58R5JjACPyicnguTHTG8QB9V7ndEWQcvDA1utOrYQ5k"
    b"hd+5+MyrgO0UWEsyuznJ1wM/bEJ4yW2yE/DMgJ315JRB98OSyl2SzZmIbcEff0uqN4EoID2dWH16Q563vrHH6pPg5edMe9YqjkZ8Yi2DJp6zPtKk"
    b"hWMhjWS8mIzAWgm/rpj8W7LLsHLyOM2GFjJNBjOoaVIoMvie3/2PcxGI7AIxsYW9FEomeyIZ3TYdJe3oAJIwVi71M/FkbP/FEdIku4rM+mFiUJou"
    b"qjf3JpX0Sb1hEsf5PHHOJ58ngeEwk+kst8hODfUYyeg957FQMVUjVeZQNhzqyQc7KYYgx+ru9XS9N+6RslNafaPdxL5Ae5rw5DhKkewEyyW/DDjj"
    b"3e7ogTdI7cxKRarWwTw/KCvdkaHllO4vJTCd3KPyfBxSeGGFxVsW+UcEHwjwyyeftZ63LcI9+0Y7HJh9XW6ebsC1EJCy+eXlCm6jgk6cqmGHr11T"
    b"wWKdZtEwIQff2jj4a1XlTH5hTnV2HERMvjgcv+gdYV6f5FOPQcv682PcFFYuaQN2C4KbehvrPbs3CJ7QHgdbyISIOk4qPna8Ul7jD0+cW7KyjkAN"
    b"EayMJZAcWpBkklsxSadZnDK3tJAwlbkB63hLGmvvBfLurTraEurdvsc4MimY460Ifvu9KHN92bsvDT937ubB9HPYm+EkDaJGyD4ZbxP2FgGXzWSh"
    b"KH5aATilHuujEBCqkz6KjSLPnfU52lMvQdbRiA1tr6h4AmFuoXw6NMREOFfsCJjoyKM/BDg8o3Rxv2f/SYw7Tp6NxXyULeOjbOO+ybMp2keBIx/0"
    b"2RCenHTqwNazndDhGnQCpzx67QbHgjpW8aybCClczUc8cCwRD05H9YU8eyQOAscSwvPrmhQPW54tjCNM5I2HLR2MhPsj9a7o60OUIxo7MKuzDOMo"
    b"c+1IfUc2vmevEINlhS36Xc3EPF3hgia3up2iE50z1668e7SVwOPMHjlLuA+8id9N6uj518QqbixEN5ysL5ymlHIW5HwKfo3jN+nFwlUy7il5kBg/"
    b"eMPF4S5Cx8bapaOxgI+YwQlk1xaZOgUEexQz08A/dTV3MjfM2pbm2Zd4iEljL895zkecyFrPvi3PmgFDW6wlwuBDFhOH7ITh0HE+E5lP/2QRQk1H"
    b"29m8ROKq7LfCSEVYn3IH7Dj8Tton85/zy/yPx51ZT14l5k22JKpQwCuglpg1tcVL+28d04ZjiG4J7vCzEpRTCB6ThW2FW2uDYG9cO67DqoYyCq6s"
    b"nE37HUY+3iR0xfjHrDBp+IjLGJfC4tKr/4/GhNjo3yVCESJjJiKPlIBLweNJ9yTUOOfE5/0pjDNHTp21cIbVBD6p7uLAUHGk1o5sS4u3KdtuPB1q"
    b"OFhyTs3Aem1AYrxYRgMxcBzmhxUf8/A3S5To6zYn6/CPnWlPfplJZqQv5TDfdM87Ap+/XeaHXDbmi9ykT5Qh7rCC4z6oI6aLNWTPpONZ8rH4gQaf"
    b"X95AbsWRoFDAuzHbPEvHOVCMHI/BirB5rGHI4SGeAs4BERnjn+BG8PyC184c7FT3DLEegy95CGkeIkxe0eas4JrKBeAbKAFEqbAaiUIYBCrJhkK3"
    b"l08/Dv3YStFHV459KSSy5T5C59qbWIekgeOEHbtXaA91hgMIIFXIatnTu4Df9ghn2TAvoOCoN9HfDN0VreONrj33D+LWeD5uPXAl6ReWjD5owpCZ"
    b"r2plW4Yc+aDonQDEd/n0xi6Os6xdVZxxv1teWfO6byMv54kfmvC0fbpbz7M3derJHPcC7u6uoPG7Ezg5sfHCH6EO/DmCMRkc8sRFfjhu/Kjj+hSV"
    b"vbAx+Ok4OHxAqDOHmPTngJmcuJoFOgqoY7w1x95zFRjxBlLpAdMHCwVMPKFNOyJQ5S6ARSzehnNQ5a9lWvgvNlvVHaaX94QR7+FWLIcSXAByYj2i"
    b"K/8s82e7lLU70W892a7/lnMKHBk9DMqr/A2lrh+gCJjc7XMSxgvRKT8sOs4sIza4PVCPYfqCW+tx4uljO5j1i5jHKT8nPpE6BQW2xa89LnnMKu0y"
    b"H8yXjPOl/+xiE/c4oGHZwyeSr14yWl3I8Fs+YCkfZHC+SxLEOPdFht/QvO99Jpx2RNmwCQEs/jVYvyIPunIkOo4ni6VOJBI8OysE/C37hJmXH8BE"
    b"5aowZQ7xLLKzAx1ehVn9TUe2uIOMtq1qndFjntbsteaP179jfonXSNw1FBBusgQQC2j3IejZAI+3JJKZDpC91wGEeNC92KJU1AA50TfAa2jfIkh0"
    b"UUeCEInMkaoBbshZ04eDBMJh9CeskUSv4+xuCQQ12X5MrkSPUW/up8JtoHQb5wkDrhMTXLXwdLqqwrR6Mr3d63q+pxWgvdwHb90Q7GsPB6LFYJKa"
    b"gM73Qw1pOFvRf+OeqxJa10HRV5wyaK7MM4f1obhjf2Xs2nUYJLa53rzP1puml/IAa1uV5jNyJMEbRsCaI6Ac27rf2Jdzk6m1n/jaPzvGrm/B9YZ9"
    b"ps6jXi/dAJCsMc+Q8RuXLeRXguz1ETR+Arw9+WiPxT/f06fbgHMkp/s+WcwDgKvcMRSu3ZRuaPx3zb5xZZ0C3aCvFsiT0AOEzlTtwudwC+RGYLve"
    b"wbnO8zBCjnyPEBGyl0/ejT84iuE954Nw6A9u/M1He/xGmg6bOsvp4R4dJPob6gr4ZTQL/SZaIrL86RQv/magJQTrdSW8KXGnWdrlcIIiu7L9cvVY"
    b"BGEZ9HxQTISLgAHQbn3SLMq+9z2/5rCQe0pNvL1ZP+p7hTZOp0UcK1n2NRPWbXglXVZo6JSFiQU9zb0SxvS27Ypr+EcYXhVHXi/02SXt3hCKcLp5"
    b"/7+J4gP4xPR6AHNJwfYPsbwCkk4+7oFDnOA34ztB1MEqvA6oc4lYWMjbBbYgG05G2MkHQwyfkCkZ2O6yzyUPmRG6UycEOPdj+uWq2QcVnzRTrWOh"
    b"jjZGms/JGt3hKM93ryz8uzMmnHmOPuaL94xectSDRZqemPIhGGrHSEmo+eiIwuNjEBOcdQ7iM/KzJX7iTRt8NesGLwpMAieORScvF/jA8ENmZ/wo"
    b"TdnpzkHpsCu/xu22mR/YON7wBg6KJiKN3ZrCr6N0BbLn2ON3+MQRcLlA5NgZs+Pvx4e8RCaatPAm4FmGLXts2D7jCpFNiPwVnxx7z4iRHLONZOzJ"
    b"4mKKWVx/whuwcBntcN7D4bQhT/OKdaFvSE3KLCBaBawLkG6aFc93dWk3oRBYrfe63fKhBfvsnKOqPoVPrU968GOSlbgBKYxm4wgjZgFF9xRwdGUV"
    b"2eiiu5DuGJxVSNTtrt5FlNU8PAcvPISvxpIoC3oIiG0CGkrb3Xv3V1vb0T20dpSQazX75E1LPvQSkPmhKD85jpUziYJyJy0w/pnajobIYSvulVWH"
    b"rHIAF/the2wS7nXpk0dx2vi6441p6GsAbShqdRQ7eYHPXxyesw0ncrGnihRRSzQMAEsPzERxQbx4M9xpqCqyTQLmikgE6yx8YBGoJahj7qg0+J0e"
    b"0ECO4lgpeoJSwAOgB0VRIbEA/7ALm2LeEnaxoyh22nryKNAS8+7xcqU5UtSps0Uc4RnioY5V2Tzy7O0H6jpzf6yf109rPV64PKWFDzCR5Q5rSwJ5"
    b"fuL8TIREUgCR0jFzUE71GgdUHB/J4ENuTqlukBj9C3Enzv/0hndfL6TRLI+Be/Kmh7ky8Bi/7cyu+v9vb/6ysI93GryaXOvaBUsnfLbVvjMTcorA"
    b"L2hTg2tBmnvLvmp3SNIRTXQcLoE/COAkEifrp94gFd96fMEpOnEuq3JHW1Te+ZHwicPd332NbQ1kvD95DSB8UOFLgvGwodFqx5zOsKhp6iGIa37f"
    b"AugvBNCGSHIC1j9+1ZyLCnFPoqY/I/q0YeUfIvU35NG3zpwqxpR0Cd8NAyz++sbT66FpZNJ5JKljnxR1tEhNbECHCLRm2aJSbBghQenkYM9KBH7t"
    b"lDxu4/D53fso3gv1AS6Q9Q1/kbcCf/T1BB21q+s3Z+YHWM7IwtrNGXUWIFjGl3jdj+ST35yhdb+zwHYuK1BvahiLq2h0s9lENrGIqk2iDEVRUWj5"
    b"7MN7QRzrH96TpgOScHMmhVcL5O5qZwEUrcioW2ge7V9n4H+oMAmg8+luzpE1eh4gq243584zKK2n1mdlbs6x1HE9Rh+WsZ5/eI++ihNwLuDdnDMR"
    b"mjsPCDfnNSYRoQN0KhJP03QkHsC/QJDAP4aLcIFUhKsyCfSYgaIBLsKuuUhyGoZf51Hfpml4g1qeQ51UgI6FY9BXIBYgf+bJCBOOmzfmq3mYiSTD"
    b"AAf8jQegAGo5OoEfgjgPAidAWx7sMSz8f2aCg/pORVCH0H0YJOA0FmFlGFGEjbDosE74iaN3kVgY32AMRBIBJpIKR5JwyYXR6zUUk9FFwHxolcE1"
    b"wqR6GLcVJg2HcSfTMOovjLuGF7gglArjmjF8kwjjBhIw4BQMHRpHL9eomIzLhcnTgFmmGgfMJ2VcPUDa2iMkkYNmAqMtoJ05D4x25K92cw4gYCz6"
    b"YhDnUr6Gwjh0j35oGBQ9p8I0QIwuTzeL0uRG0xPtOkCNE0g5DChDAD1+TadOvKcTEY4USThLWIDX4oEEUGkqwswBUUDoIzTZKLubTB254E4PgzDo"
    b"K+ip0QxwTYebAzHDP/L7dJvmsWBvaDS2BmyH2TAbwP/CbA1Ii1uzEWZEBYDw4iYF458pDfM8gjFRhJrjhAojsQ79wgDJmWOvzT/MfDzCgABIheGn"
    b"SifhEsgarvEzgGpfo1m4i0diMqJJ+OExfjE8SIbAzAQoGYBOeF5Q6JXZ5Gk41dnrtOQh+2Qk7qQFkDYwDAYDwsAlC+z0AmLwKWqv8gXINGvC52Fo"
    b"nHt9+pFXd6JddJ5EAAaCBGoADYQ6D1iSFFG2pYTwC22LyJ1xkXsSk3QnwcewzIuZKI4jOb6OvSAE0EL6a4NlkegDHgLMMeinCpqCgbaTLyARrdG+"
    b"RuhAPcyURtxz4J9XQEVh59fAjQFwiM6S+AfpF64GQgsExjQFcwVwB5JVoIgEkCx+O48BXdDT1Om+iVnx2nhiCCe81TGZARrL8NQUtI4MkwYdMdNE"
    b"GitZrGMxh1Cg75LrZCTGQwHyMAxXRc55H2YGLwAoya8KK6B8nqgTzgYO6TNumoAZDSTXNON+byofbgoyP+2uyQHQAxcF0giJSbAL2CmYDDXMc7Fp"
    b"Yh5OBGLTF/hbUDfK69yWCpgUcrohMFYNVXuFwWCeMYPFkPawOCyFuM7msITFYQnX+BhENjB5dDLC1pBlgfaiFEHULEHhU0jpryOpJWXilA0QfLFY"
    b"KOM78zX6N40k5oCoMJALXC5pMhl2fasGbocKu+ujnqZhApxDBHKRmKlQI0RlRjgYCDEj/QxH07h0N5L4tRuxpyRKjF1k+YJlLUhr27JGIf0zeMaj"
    b"JHbUIXlOIvNneBLBZTCNbBxZA5d6uMNP6/wc1Q0E3pOUEKsyOPj4MbxAKeDWYyspx89i/+A096XRWQAvtyD//eZszMs6KrHSwWfRxPHN2dc2XUXN"
    b"QcFv6AlawX6U1ZCZ3G4PgwD8+S8//83nf/n8y89/+/kXn7+Hq599/j7w5bc///zLT+DyV19+B70K1HvIM0Gt+QzFTM0+C+DlHvPuw2/9Vid33yo1"
    b"6r/1WzY8jkpk349Zh9xAlXT7odi4t2sc94V8wjN7gCTGHjB2C8AMuTmzSmKnwhysvc/HOXU3Z5//4vNPv/z2l9+Bof7y8z99/vnnn50F8JeX/F4F"
    b"/vUfA5//6vNPP/8K7n56jCIo8eU/ARa///I7ASj1c7gBdMLLn1pTzOsLdbFa3JwRh9R8bH2EHs+J6Y0eUYBnvrFncZhtMnIfbJkbQ16lMXvfiLcj"
    b"ywf0UBbp6VXsB7D9PjQUMg3WzijPJPwXjK2ffPkDwPYfHibA/fgVhBBHwQ8jxJEWNXw95yUbNyjX32JMhwww1IX5lDz/4HxpnoYaIGn5rwFluhk2"
    b"VHhmECJIdcJ/BckoroZ+HII/cnb2Iep6d6heReg7+1DvIboOt27vS3cPLatsFEFujsI9PmtRD4Cd0h8+/zmQOZAo8P4vP//dEVED8ugPHrG1Qqfz"
    b"o31c5qSiB2cf/u0nf+bXt/vGAYa9PeEsAMQP841Ckl7K+L8Akl98+UPEhV/+IIDY7gArsJVjgCYpuhon8JHrtukqYWlDHt2cWf6TK1XaFLBuqn5l"
    b"os2GXBP9AWTFLxHIn/8Rgf3lDwNw65G0X/7Yb94JRjHwigm3C71Obn/T4OvixjNy28v7dw/daum1seNxf/kDj2758gevIQDB/sLoHfTlvHQQGtlq"
    b"dGBpnWx/tl+bOSIeynOxxZk/JzmyVgiw+EHLfAA3ePX25ixMOxqAJnAxd3d/7UQJ0iRYj/wEUPUz0EnO2lB/pMqYWT6gKxtnppvkeYiFqfchzkL2"
    b"PiRpyMdPccqK9zHO80Rq2IbFDaKBg5fvDQ1+praSUbfEbdVHKiIwqHvmkXgaskcA8f+MtCgiIHvajelRF852AtbHYM6wiXPCMsCF0IdrrGJOxNuk"
    b"5bY3zI2nZx8C0cCrrWIX5wPIrZ+CzfCLQ4s/eBT2l27eMBRHWWS1ICPlzx1dv7lPe0/HG/p0lP38Z59/iS2l3wXLCNj8B3Rt4tjKqnLAYtLdbxHp"
    b"9yo4ruJe1volMNLvgLD9CRa9pjz61edfBj7/Peby7wNYMv3qy+8i0YQQ+PfuEX3+Jw8/wpCxePBU/OEjt/KlHSMnrEXGYOIauSVoFeENiDAZE4/6"
    b"t5EO//LHxKR3wwa/NHyF1xjcgOLdT0icof2KiMcNsgThKBPFIsz1yGkkoQUdIhHNS2J4+msSu1gJmZ8HxaLOHDqF+DF2UbTghZ0A4pF4FKC5h5BA"
    b"gNZiapKuI/R50GZC9flPYQ7/BqjDpgxs4n/53X/7yX8/YM3dhdUERpNooM782/4rrPbQPICUMds3CRHoCfXimBi3zXbahDsk2Dn0zj2+JbaUvbLs"
    b"UUNuzvgrDAgysX+XCFukmn8FYP62r4Nz5K641B1+R/aA49QH7BXineDmuzUvr8S5pBwWqcgTfut5oqgbsqZlEY1TQRzyBx1DfyD3fj6Or0lqmgD2"
    b"A16XBNvXt7e/kg4cty7k/aUbP9/7GKPEOsbpIaVDK7aN49pJ66UfD6pJ9nAG+NB8ZR1jdIgHvGilYb107IeYQBBHxM8Sc3vbri4C+HRtb0c4Uubv"
    b"mNpUjHp2DsjSAnaG9Jl3wvAEeay891HkzOErdCLhId6C9hWcubw295k3bwm4eL1LO6x7GJqvsWkmMdp8iPdUWpQjreHRQpUlW77zhjqXRgcYDmLO"
    b"auiDyaWmuEAqx+MFYSllCUJ7ZoeayM/wZPjwwK8ZUHHJVX6xkOHSSiux7X7MEf9sujdY3v2tJV7hEVKm3/uSkxflJDjv79CT+UZr5Gac7sO7d+bw"
    b"3pPQikndOI/CJ1pnvjHzTNzEYh/e6rFND2e1WgpXmihHyD1uCacdnPlFEc6Ievh7mE0yvf8Ahsf3lrrGoYcp4xyJDe+b0PwtOO/Mh/cLZwstiz5t"
    b"KeQ6wBXRATbloZanhLW64GiMpDi8KnpIKT/hg1tBeRAOIiXdr2xf47BXwtK26B5VWMkfDmCiFCQXcEXM3gctAg2/MEmIos5OKXkfYwvIfg5Ghe2s"
    b"AMZ/espWsNnG3Y4pf+eS4TufvxZ3WEwQJaNys4MjuugbvzZf/gaZ4lUx447UnsbzC/FCFFnwxnB/vVjhG3jYZEcfZB2HizH3EXE7jZFgDOYEBxM7"
    b"Y8m//PJ7JvOakSG/WFzsWOMcEpKOVw389NyLvKmujMXKcACLmfOYWjwjeR8lFV+ykg85Ud74ktv+dhndDpW1cA8Y8/uHz/8NZOb3AeR/YZXoDK79"
    b"i0+wKWB6RVAS2bxw/ceYfgI44IDefB8xRdBh2lw5idDnf/eN8fvPziED0WORmOcYE9wc7k6EQi0mdUNi6ghXvP+w69m58oENvLfYx0cCxCVByOYI"
    b"H8DIi9+4On2VET39fv6vMBv/CF47jhkjenKqQMfWDqLn3puflnF0gYA3daGlnH9ihW0xfQBbW+/fLzTR0bDlk8JTvMKImz49khc1DtENi929iXAP"
    b"w/w5gPQrb0DjbwG+P3lVB7mkqqdZl1z1MKG/SiHp81nnapaTLMjrBzME+f8VUbh6RZEaWxggrsecjmTNf0KhHIs+TplDzvggiJmT0iYSINQC0vwX"
    b"X/7oy+8jJY6lDxT+X0zR8rdw/Udw97PP/xSANr8nj7/8JIAWOVDIFymy3ycGAAYWhw6gzhHcX/6ISCknKqytIIAHPAUf3uP9GuYcowRx9SyA/Wuw"
    b"P7cS2qIAU4ZQbWGshmoHzNNoPgQ+//UbYH8fNTt7tU8FrUEcdQfd/IW5MHCiYcekE16zt8y8yD3IvtbFe7P0yyonkNuORNmleGwj1bnl5OwFSjzs"
    b"k7EnABt133/5j4C0n3/5bRM1JoHegQaWtmeBOb+VRWWC4n50HLXvQieyLt31WujMyzOyFQfNNn6IDohxN0UdN/Vnn3/pbiqHF8d/QEPWoF8Wmn+K"
    b"BeWxOkZZBfDrH0kmgS1CP3z+30BFY/L/mRmw/Am2flCAFvEByCMUwfxpKIDvkdP7DwcOcdlcX34X2PCvD5bUlz8xOf+fyAwjLY9q/wsK/f7Ky65I"
    b"hqIVq5+/jWuhqz+Dyn+MIsMnRoxeohHjkf0e7g+g+fJ7gdt0LWyGAb8HsM30ATS8n5OxmEFp0iGC9B/xkDFuUJrBT0Ae/Bx3hTQUBhPG9K//9+e/"
    b"8AiKP7bCjX+HUfLP8I+AYEY5f/n55//6C7LehALZcP8LWwB9+Z+hyN/h7vBCHvJNfwG2EnTzhklGzf49QjRq+O+xZPuZvQqIAECXBFR4FDH9M1Nr"
    b"vjNV9mF7liei4vDnfg3VKqAj5Oq47SPJ8JdOInOqwRdizLponGjtr46p7CXFSmQc2kmonzDXCA+S7zV8iEbxrjP8JRDJQIfiBkiAVDd3T8s7tC9N"
    b"AmYlkcSAqsi7wFxCmyx0vO13NOWViaib9R7UReTdeKWQFVIUYC6I6hzFty+Q113E6WchcyezeUeyK8wbfMICuUbnWkBJAA0/vKmBBI2QczidpUIo"
    b"AOx452o8fOj18tpqbsFPRGeNQ5mwE5ZLvM/7UJD2NO0qazcuKjicdQM1PtDffIP6+kB98w2G+EPSLoa2bNyYZb8lXUjKBS4VpkN2n/YbJkkeYk+X"
    b"lPtxJM5dXh4/Rl1GEeiXl5dXFPSoicZKUwJo/3MIvQyhzhEOYX6vLBhI13gnCRUyHz5fv3s+zCZvGPxo+nCI2eMpDaFJDpGN+xtJOUyaoqqLm4vL"
    b"mw9P0ExAGl98Ba8/ffoKVYI/qBr8wRXhL7yL3JEd2zl05Iz56B7vf20MdVFbi9qnT4g71DEmrAgwjVnjll/ACMWvbm7OLWjPL81RIzBsrKN1+hsE"
    b"QIScf5GTxTn8CeFFAPJiuRK1Xcs6buUcvzm/xER6g29gLtGfCPYazJGhdgFiVMi/X7QD6uZiHYKpRPQKWLGnGD2ypxlN0foSUZMsGoHJjYuDqBD+"
    b"dxlC5yHcKCsZ8A5OsWjcUCHE6zdAOegDQg18gAzcQTP27Ok7ZXSBZieAIZ5EzDn+9Akjk4gJE/hrVMqEnCRE3pA9XBhDNqcDMBM0hMsQObLmxkGK"
    b"Zr0fTyKEzqK45I9pirqMwq8QMeqOK1xemxCSJmFKDyO6fMLUEsEbnCL2VzlvzvElOtqqf3EeJBWD54vt5fm1Ax3k+bPZPO4fWkd4u3yy6CltGJoE"
    b"0lW8OHctJ52HWvBCmZBqMD8vVkBbN89Dx2Nz4CB4HvjR+eU1njVcB+B6ds6WoS4uxMN0oRn/9OkCiE+MmAcblISvMA14Ht2gohFJuDyeS1AN5str"
    b"m4LISFDqxlp0DMZ17Ma5PSmEVHjdzXfffOP//AJDQdrHq+vHr6/dw55DKfSGDJxAPSVUMhIl+QIxWGQiGhmEVoDsVkbLhffAqxeXkakptQF1N9Ng"
    b"PKSp6pzw9AgXM8U2vA7TDB4RmUVCTVAJfhDZnON3Ht47aifk4AVLkeEubWQdeIwMJ0Bm1SQeUy8jtUwegFQp4XVW4Fs3F5u8fU0aeZH0gL7OQ+fU"
    b"+SsUikn69WKEkM8pTKsOcnq2kWeOAi8heoZBXTu51Uw8n0SQPCdYfn0gJtM5OInIm8tLGydErHnISAcfVFjJiI7QPBAheWnKSqRWNBHEvG6kFbDB"
    b"UI08OiPmAisrS6Je27T4fOlqG2kdcsjGhYK+rom6cMy0W0SachMVtKWlCfOzs1XEag/qBSGwPgGb8PxXlgS1+Jlwxe7GLBvGaDzFE0Bw106IL3Zh"
    b"MgU/xpJgrJETQS5/jEGL2n09W5pLHeo34HkHjpXxhYVlbPuAAvTM5fE5TUBKWJRgFPGCgBV9FWxPUYHmzq1CCD2hpwVYyWCAXiEGeb68BjgiKukZ"
    b"86L7CdbI7kdYF18jsI97IqdqQE/mCI56e0eo+7imKWjRuuh5SARyMXldNA9rAflLffokRiT9jtj3NzeEOT59Qgi35tCmrWu3nDgS2bsbMfLWiba0"
    b"8Iuq2qOQHV1ZtHCz+2Dqym++2b03L4OEar4lbQMVkceXUfIcmqcvryIcbg7UkYaPDcyKY34lG5bEw1sQLp7Ml8SEPCA8AFb+7snfsLtwaLjL5xGK"
    b"dV/8FmhtjC0sjLA+e5KEK0fJkDWiZz9R49ZwmDJNJrQxjsXK68SAVCchBphM1IZLI98cNPJR+29ofLUAMoXJNXF4stwILSbJr5SVVd2wy2PMWhX8"
    b"+QR9IPU8hMQi0VwvgDsTd0dM4TQyYdCGJlfEHbrkZcO8AuXKw6VbtvHGjYd6oZfFDUs5qBVJ1JunNFrFbC+uePQFUHERwvdZgAOeBPGTO/B3SIFJ"
    b"BPs+6IFVwnxUBB0PTk9OEa4wU4TOA+foNcyUPpXGCNZvw/QVjZgHVXj+TozAeD9ait50SjBI4IKQmMP55ZMPIxxpj+eXSWwzFdGsmsR1AqFfiRFB"
    b"lA2+70YjRpr5CsVKATb6Wzp+5X7EfEsGdUV7sesnR4JWVz/G2LVVGgCH6oD4c5d/OxIOMhjLS4yUg5g0nSrzAXJL352jhUgd+HlkgMX2jgBeyz2k"
    b"b57MDURXAkgc5N9FrAvT30On8IE5aqCvdXRIWfBRSQsPpYdq7ub8rZuazq16ZN/RzVu6TOO9SlbFVqlQv8G9glPwbz/5s8B5EI3C+lyF/ZB0YNWq"
    b"lOrZmyeybeDqO19wQaiR9+ch6mOI7IRGRf8U5+v9Pl7B/CMoRN6ch+iPITMRGJVyRNUdo4biZpnzEPMxZJ1vD+X/M4pDfvldlFb05Q8RKFBUnZ2H"
    b"Yh9DeK8xaZPkFpthPBQLhVL49XmI/RjCR0KJZtHvvUm0UBS9Pw9xH+3Zum1UG/etmydFVFGt/wO6/1scUvx7C3yo9XUykaBSifOPoQk6NAkV/C8o"
    b"FInCu1YRjk+OEgwUUTUUz8IoNZfT/wHK2k2NEkmWFc8RrCtc6q8BMQjd+G2CSqKxHODD+XGaqGEbqqQYcuQWGIPHoQVtdR56so9nBz0Y0kX8lYm1"
    b"ZOyuzodALueIDcy4kj66Wd98sPzQG+y9fXt+frW+BHMWH4B/Ef3um/cfzs4/Rieh0c2Hi6fzb86vzr8BLr4G4N6ja9lAlx/Q5QRfnqHL5UpFN2fn"
    b"Z3DzdSx1ff783ejjpd23NFJvLpTQSNZvzqXROeiDc2emwHkQ3gTPfU8OeW3f4XkQKNzOH7C5CZBm6Gi8MFA80k+f0BUYPiI6p0f4Fj27spDhwMB/"
    b"+G79+W8/RiWk0CP6QpaMi/MIXM75xQUJscKobLPb5LFbkHN8aIg+cYE6397g7i/4y9DOvBwSS20LwtZSVoHtt/QVVgwU+pbCBQrYSOA3SO/t0M42"
    b"QtZBQjvzAloJBq1uhJuL7XfSx0+fqMvwxc68Qt3YMSTcEFrBhEfP5jPq2UTRTFKEG+3mgxZBVxbiwOXAz9SFqGHXxnoBBAhkiN/h1Tv9m2+++kqL"
    b"2Kn/5NbOyv/mGwduHM9DjiqXHyirdbwhBLX+ldX8t5iHfdc6z68cjXz6dP75T9CquytD3iYEvHTUwIMCC0S7RArWkkDQxX9ztY7D40DQDmlIHjmn"
    b"nJclAX2IAsjm6Z1Dfa9R+FDHFHUO0xz9D/+T8MQ+h+E3Y/7+H6IRA7xGqGhN0Pm5HeLb3QTXEV2WgAipEHsZmh/uuVDiMiQc7pOXIVnkFzcXux+x"
    b"MB4K7Owf0RSFfIfLT5/gIUWhx4fILVjk9DffzMnv9zc08803Ar4R3t98F6Nxa98yqSsmGYK7GOX47br9+N08TH/8dn2F4HZEdpGSQNkHF5KuWtS5"
    b"vjlgCj22VPD628MwgsBarlG6HiA0XJ2D8jr3dHUryvLbujp/b0hzEVdCF0jUrJGgsXZ4+u+ieH37xXnQHvIagH4fRa0jqehKJiCfxni9t3/BdG7t"
    b"VkOLip5U7x9Q0bFTzYk2SQFBZnk8gSf8IajvQP+SswQbFWI0hUZTFXTIFVI2LREqhMh2vatzrLDRBo+rc7zB4zwkSNoVHcLiGcghRNJ8rs5BkZ7j"
    b"IPIVkrDPDhDMo3ovdGvaeE270dEHLnTzizEXwKTWNeJT1OmnTxbbWm/s6YX6EQTSBZa9YOEiCSoA3esbCXl4On4LvYEiDJhgXwk3yPL5Dok8kM8f"
    b"v2M+hg8PhvjBNU5dvibVbDmDqjrF/UEChYYOkfbpE9ESUIDIscuw+WBoPXC1bwvGo/YPInN4uLYqo4gJqu7cdnR+hVTMV3zE+RCEwldfDV2PLOHj"
    b"Log9lGvhxv30g7sqaCz3+/fDo0YoG0SBWOwwMMuMiZgXF/x3ZHbADrKubA0l/FiPAHV9+gQ4DgNuUfzMpiK8M1O/0EP6VN3cHGjKIiq0FOlHVYSy"
    b"UYwZtBH40t98g+nq8toSIRbNo3axtseqDkWgLXp7Uq5Q65ZOXi3I7aEXW8GYZvOlVRT8spNlLWVkFyb2j7f8V+sD7Id2ZRl806PRnoZDltMAyukK"
    b"XmCevZivgvF0MbIFyZGmvAJHYxRZLcDrQIcV+KhXUgIwErwYmeHfb0nhv7Zyvz7/khQyMQGWmAMMMHHBg8vjWJAewtPtpALEAhh1Ojjl1hwS6YGq"
    b"XF6aFzeo0HfUx2/hNZgQ59Yko8eO3sDjyhM06aHx5ZMtnRxiavwtFlRX42sXaOCmRpAcxNanu8UWElp6aIbaA0K/IQwATc2+DeMnVxczNBsu5iYR"
    b"hGuz7MzTmaMDQ51MEDJCkhDa8IoBBGWebU4WEswlcV6biA5OAel3QBZZWMGhb1wMzBkgEXJt2y4kZm/HeZUb1JnpVnzlYjho7gq9hMLRaCCN9m2Q"
    b"k2xlFCsXSMbXUN0GyKdWA4oKygEQBZICffBLUky5CM6AFhD50TQAQEesnnGu6s0BPgfhf/ONY+wWKGhRE8xtUllDnxMjSMCLLGiNCnDwFcIBWLQX"
    b"uHFTVrzYMGHMS7TCLykrhBe8CKlc2pgAkielrkUZRR6s5wLMMhgu5BVeh3AQzsGGwws9TqOLJKIAXKbkm91gHXbQj25jxNoJhOOW2PYHY2gGxhAY"
    b"M+CfXRAt+PE7+uNlEHxF+576iA2cI4sCfY4AcaDdPznE9cbNbyGCMOEGuw8IONvev3EY8d+iHp2ewZElhT4viEC9cPgHPmY/sRcdEB+QYWhk7BIe"
    b"udmhAEXh7oIAD4LIysMkgQlrG5y5iG36pIcdjRRyf907HFHnH94bgt0SIm6ELE+mqf0RvjN30qLFDG4TkAB8genwW9Ongcurc5JIiBKzsDnoslyR"
    b"qwTQIGGqRVDmoznYY22IBk7SLs+RuA2aHZ2j0VkbrMjAnENAUJrUc46rOxB/2HCOduEL7ormR81sy9iaDgvGD54Hvts5zG9PHjWCXrgaMR/4NeL6"
    b"nDKqYTOVYyBkBI6jhvBsurvF/iuyJ0jHcIu9At+aMAMmVwDaPXa+0+34qRXm+ilJ8jOp/MsfowklQzvYhUEcicFz5PfSC4v1QRHLlcEuleY2E49r"
    b"2ZvFvZhCxdCGbpenRlLpLrSQuhAVEAFYYRANrdkO8CH1eSjzyixMaqEE2cCX/xVHSf/ZuSkY51yivQ/eUCrO3zu/9opCK5KNYH3AIX8z5HnuPTTA"
    b"53AUFF00w57nn/9PnAr5N1D8e3PfhhUGNf1Diw/P7Siouw9oMoByO90BjZ+jTqwwqDceQeD4KcHET100cG5GRU9VQbDgm+9PUdG5HS71j5Y+g/S3"
    b"rGNevrEoHGwKTbnBtMLrqoJsp0sklVHyn6kogaw//2doBeVr/hNJoQ1gB/Wwvey3rQRblHr7PXlrWX84aRQd3gLjiGCiPghxZ6ql/bHmU3sbvTuk"
    b"PdtO0ScXDbeYcEb8FmjFKmKo7cUCLSTq4sWlUyqYuyOPRRXO57cfCyJJlUSL5OitX9Ko9WFp9zjWCkmmx+f1O8/VIA/eD7EyPKhQLKwPJ0sJZw5h"
    b"ABOIex+avZtCG2/iw0Lb269pHx66/1Pvtt/vD4CckDhDR4Kpe8CSMlYx8Xn2JP1AE+XA1rg/MrALRJ/fOuSKgg+VISCidxFDk+bmXC4+mELTm1SO"
    b"qB3NGRLWRHwBUaMLS8ja+eYmKsmmMPTq839FSeFmKvMvcfTfXP35j+RQFsSNZi2y5Hlu7WU39aeVmy7ITmWHsILwZXisIOgOC57fJxniZicoivlX"
    b"eIvZHx6LnJ+RjqCp94KADtYRRHsOTSsavcfPoZiAe/38v5vp8XiHyOefn6hPjgbz1o8K8tGepP+ntWPZbeO67vMVdGDozsCjUeRk0ZIaCY7qoG5j"
    b"O7CNNgXBBSmOLTbiAyQVQaC4KlAU6C77LoquCwRN32jzDc0f9TzvPXdm+LCThS3OzH3fc8/7nGuJBQfVPu3Pv7iekeiy8DIm/CZ5HPi2043iSqrS"
    b"7MfTKZCwSaoivDu5GtXOKAOuUG7PTLHMahdXcR7a0H77VYv3vgrm2phHiWfSgT+MAHQUHabD4GK2ctsgUa3O4VD/UXy+D7KM24Pmce5pjinOk1iK"
    b"HqMwnwRxcFGwhjC7j0YTb4QESBD748e3T4bJlyl6qC03GikzStRS3E8cbpNLs/5shk/wBx4ktglfyE8uIZGsUlCeXPCInpev5+XiEtOLFHUf4vvi"
    b"Y8uP0KK+wPLmkVJ0wHMYO2unfkHOQOwvO+MsN0W3lzHwvZqym6ykqcA8d8zGZDPgncvCXU0p8s9l5Wx6cVl8QKrPF+UCGi6cyzgw7ydwclWaE7Pe"
    b"ZX8yAZaP03oCOz6fjsv8phyQR/RsCtJfcjEeZuPpvCxW67Q4lRo5fntaLhb9N2Xys5fPn+VscRi9vk1WWCPPc6y09j7AmGQQCnDkK46JMdVj9MDH"
    b"RwyLxTnH4jxzBuR+TTO9R+qI/vDW3d1JDVTw6VoyL4yWaPs2coV+BHvluibXZg8gE2jwY9jPBJbiFCaH/oLn7CNfsLk63ac9oZ87GrRG8b2aRcPZ"
    b"jjZxxqn1kga4f3yFWgbFXo/m8/5t/hr2N6HDwaoGxmDSoFr2FZfF3oI4rHL4YnoT1PfNWFA1XLY6BqIkKqBfFKo8TTt81q5uYXoq3xW850l6d3fv"
    b"Ip9gEaFEUMhOOlkJ1BOJ2ZkbxGXUE5f/U4USfU2hPw2cN1WkuziaevmvokHmZ3/HSBKAmQ9w29X5z28ovIninP5tudG/uXXaJRjvoSnxK5PEQtSQ"
    b"tBQ+nUllMRgP+NNxlkD5M6sqbQeMcHdnP6RtX1eGjQZJCYENMViM2ylVGAV7+ZFjMPnX8SyFX66Nl05n0LZaTWuLwgMlxSVKWxXVa+RkSuTbw9O8"
    b"iKBTZAXALojJQ3odGEAlJiJX7spppZv+gnArVD5D0zOIFYyPqi1RpO1PXz39tAjipVQmoDb5hCobNYd51wQCovfMF7Trn51p0edPsifm3hxLjMwn"
    b"IvnofpWLGtZpniRniQgZy9MNzTe4NIdGxGWh1hYe+6Ojlr/HEgq1+lfTSdmalHiPpoZZod4VucmFRy2kVRUxgnbFa1aRGBU1+sphS83BLpdOyQ7m"
    b"nWUCYzSlRTAshhAUul8TKCf5UqqawOLUWX80WQKIofaWtbS2SXiHylaj0p3eoFLXYFvUFtc3RoRuh8wma8KgWMDFadUpXLY5Wc6xRoZem6R9V73G"
    b"eyZMYjk3LeHw4jmIdlgwNimbbcQCOrwVTEkUqaurIH5KyQW2HnNhVZWwD1TIBAWQn6taP2BUy3kTpPlVcajrhGaWc+uSrygAx7PmWfiFSKHodh/d"
    b"mDRBSUQcS7qAWgGmtnJm2RV6uly2lza2eS4KVG0YTsUzvsnV2xmoHC7zRQnyuZyNvPVzvWKPXLgoOnG0XLReog+njC/nOVe1/9Go09SM2RpfcDqk"
    b"+7dzb4ayFzgCrI+cQ4auXBnvdw3a+gUWySWjHDRKW5UNCtrf+CXAnj+C2GaqJ4d9j3wUGdrTO6OTELrIL9D1KIoGCmesO+pV9o1MKTTkFA+YWDm8"
    b"+QPfoUWEjR4MS/EBQ6iprs68BCxxk+Atu0uMjmBeHK9GpAUziwMU9SeAUBhSPWJYFLHZLAs8UUaoAkvzrAKlIWZLxMlg9QhilZxmP4o0HPam3V8J"
    b"pMtR7DThRy5ypoDe7vYQv7eIXlzj6Y5IW9Vn4kyIhPCJ4jrWNg8g0FKUtHsQlUGCJAmfK11c5GRrpgLPypumr4+GtO872WoeawNj3YCNJC+0J3uG"
    b"W/ZT9n4hhA629b+87EqS04bem9EpGlvdzoa7Pv9pteGVt46aoYu1l025cBwaiBN+wXmjqNJYAPWK+PnggCzGJ+z5B8Wp9HSBfmZEj5uWlWaVUcXT"
    b"D86cT+8KzCO2Kw/UM/OO9cFXjNPuHV2pkAOj3FO1BLmunbjm1Llk/ojkMA6EwONByVlh0uJECpxRDN2UKjV897ItSRrE7/n0rhUYR5O2ekvBdOOs"
    b"9ZxCv9kC17bH07ge/sFnIqhf5EA2jrimWJ7ZLRKTP0ULyxkN6nLUv1APGI+VNweaF7zlpRDVZaRbVoEFlG8o/8M/Nkp8HdssL+22Ro1GAkUwdvvE"
    b"lA3YJgy1krI2pMoI/bqA5idlOVyIuqMyCGSVTWcCMyZBr4Ec00wFtuqH0V4d6TJTMwJLTC9cO4/oyBxVOXM+LZprV8ZP38iHve0oQbEnPkoR0yq7"
    b"bkIJDffGeoGO0axpDOQ7oO9BcTpoCD0h7w6O/kGbn2oXNMYkUpR1rJ/NoILjcZxE9okjYM3WWyPjdxtkcNYZRAgwGlJmxmXclJj/KNWtxIdgn71D"
    b"ADZD9mqByXeAOVpTGSJKPg6bA7gqEakkW8F2s4ilYge2siHamr/tG26NvROfQ5OMe7ln4xUDDwb7xKLjhkBEjr4mEXNjrCLfh5rxnwKblFfSNT+c"
    b"UDz2w9oQTEYOLHAckifQwt9Ku4fHqeEdL0dG612ytvsT4LtpiRIaAt6++oB+0Y1ZRw+z2/TM0OJ5V9xPes40vJwX0DbAxe2psNPbZ31meO7wUyjc"
    b"4XGP3G4VKyznmDhEQQpPHD7HuSsAu1A7zNr7giA+MBdfkUck7BeWn36RZEK/hNc3gqG8JlCyoakgkJGkBRSAOQ0jc91clhN6HE8xzAOwEwhg/SW9"
    b"KodQACV7yTiT+0XEL0F6efhRJiCAsfrp0UdpNihfoyY9ji0LmwBTBObbZHRhSJCLdx9g8+mhTR+DgWzw8pDLeXkem0krAW+h2cPjHwVYg99U/Ohh"
    b"qtXjirBrPOqUz1VzyLmeQDmZ6F4Hcu30DXzEYhci6rKE2xpeIxfd0qjVFuAMAMDRmzflvNWmkofiSwn73vplOUDjyMPcoNvdgZt69IHWdh2Jzi5z"
    b"55z9B349usLnp0CIXA9krIura+A4E4qHTFMB6MZkEoIh6eysvXDINfaLs/YHrhQj55bDaWgBR15jqpk5hUr60GyMoQxR2wbAeVAN4cI6B4ljb1VV"
    b"XhwJLqVeoTsYkP7l9Pri0mFnMuox5+pExePsGqWT0HNDsKSf+BieR0UURyvRs6RfKOj7mZFG22Kyoi0NoazpJk2NhoEjTiblFReEBQS8IdoL6gRA"
    b"IzR3cIC9N2hRaCXnO4K5PQ2sxm4TIWs3KFA4OAE+3LZ9IHU2hUMwmoQXa6N52qiK8eHdO4AwxHdHnEAz0Q97iSV9XoDFAZCjVWAqOiF2XVt8gzFY"
    b"hF/6g0UIEmccxRNMTz40HSj0kWcpY7KQLUBHwBzE3ihoj+XAiPR3WQwZ7t3djjmeFh8GWubnt409qs09olxhfZjVUQpnNmO/iWuIvVTcVqMp0N5U"
    b"E7PxpoD7PToQvjfsQ5XzfXt8Cfgx3rDNCGtFX1kaOT1O61hrrZpSRj1c0kBJjBvTqj5168yJFH5/oqDkYDdSrmmlOyw38oCz0DF74PoZVDz6pTg6"
    b"0nuZwvv6R6iz7vYfjWazocRqd3EaiMerNh6ZXyajLWJn4tiEonpgqqPzg/OtM43e61s9X7GASCOfLlVM3bS7w8HVRtBmQv6mlk1CqCD+VKJkqK0H"
    b"h9x7bLsf7JQ00OsIlu3O74Rsqjma/ECgHUGUcS/Y84jXgb7R8rFtPlXO8ofg32zukDoIxJNjrhTRTIvYL3l4zGwoSu0SRAMSFJuamvaTMdi8nJX9"
    b"ZRrvZ+htHYyHTXYbslyEc2p1XT6LCeUkGYE4qzlNRofHNjNJJCbaDCRxApJ7JgHJfnwl8O+EKBZdIyF5OYcyV0V9p2lvM1OJjTUbAJkNw+9ZhbvE"
    b"d8wIYmUWoJ5MllMUXpIV+ZliXGofhUl0zsZk+OHF2sNhszV+u87IOobdMw9e1RZjcnRt4GTlyTATyUvdel5NC3nTGeYYhfh0OuxfJZE/D9Cu4VV5"
    b"jmCfpKvgrtYhFSC3Aty1/vSeCql/s81A6ylufzbThI6wKPb+UtKobW4h8pqDgXfF0c+4+WWkhZ+RXaXn1XNDWMth41rDVF1m5g3s2kaln6SVfzu9"
    b"35DRSIL2o+F2VkktrhtzCHYMTsTETQcHnkn9/KRPKiLCPPzmtJ/PkUCHV7+CQsvpzLyAMqyFSFM/0HWq8Ko+XLuAtOr+FaP7i3yCrkm0U+R9oydf"
    b"Aewt4mmj0NlOcPV82ehK9n3iR9mcg0qTyC+o4kksU7AaN9qdYAivTU6qBO2EBN36mQn10SwFHu35L8i6EOZ+/jpxR8AsNX5hmyYp084v+/Pz6bBM"
    b"fvwQwPDBsdgyw/Jh9vfK2sk8KH8apWbq5rl0s8CwvbZ9FmM1OTxVmv5EPNe95WNbr2ZH+X4jU0+9xprKxNbit3ZEe+Dy1v/+jIbA6n0qZDH7u96g"
    b"KZ573/2e/eAMulVEFA4N+Z4RyFc43AZcghgvNURiPFruPHWVM2aOFzwqjIltPsq7hV4a+p1hLAxVMEBncL24lZmwqRb9gnVq2Yq8kdGLYl0hQGxF"
    b"fETJGtChFFjqkFmK3sJh5x/kI+ovb6nsIedN6mpZhLfOTpvMxfRqWrcc7WH2D8YXaoK4Ue44Jcc3dFWVG2wiXPB88GvUx0O5+QjOMQ+aD3LSBTnp"
    b"yx6lItp25Ry3KzEp3Pv77sFo6NMV+QDNL2ENTG6R8IISmBbvHx4ubtr49hjfnp6MTk+ORuHyJxc5lMQz2oMoDRq4Ym45XnviRzFhtqzNbD5dTnHm"
    b"iMqf30w+m2Pmn+VtftGHjeMVyyrrH8xjCjOVAp0YzAAE4xdCvOgJuaVdZ8mc45iRsE3E9jc6IJxfFd3vyI6Kjx317oFJeo9nQYgVRse7efpP7PlS"
    b"c5hWfIrr/ghDHUIRzennT6p1nxeCdD3xASWFfIT96YpHcSa2X6Mtp9lor9Eq2iGH+64aPgR7t/9ihiFNq7OEL2KGfl+t3g2UKQo5QIt+uGeMPbft"
    b"TYFfu8bm6BBFDQUVQGyEBE4E1p3LJKoZeYt1NGKOxkKQxo8gSJaasavtyfEoqus8nRDY1pdZP9g2ovTqwPDzZUsJBQ/4uJEhk1O9iqnGQG2+isnV"
    b"atYsK7TMLu14nlxusqr0MuT9CMXoDqtaIQkXCMUafD2G9NQxQkCV/IpjN66ZD7chrGXrEJdq0IL5Zkk875CvtVG+UIJd88hPZeepmOEAzKJuxVxS"
    b"HcqzF1mMJnYyEN4/KVD6xgHpSd2vQeOVs2JGwrv+qF+Dgvziog94Zb3e7HORuHzQbxaUa0Y4ko68/Qw1KEyiOInZvU0UDDXGDRoIHiEqd3SEQbfZ"
    b"HWXo1N9DBWfXYbJy2GWHsZYTfJjg0wL/4ROsZM8zCT6TEFB1P+MLwCHLUizmiRu54JWHzFHh8MYU4FexT/wynZi5F37qdrZmIbbMjvNMr9DYjMod"
    b"YOfWeHboghZc8xkCamITbk8Ix9t70eBI8OMT1M0tiq7z9z/hUsidTvzz8WToej4KjO5lQtCZDBvVwF26TivcptVraxaJNKcs7BbDhWI+gkSvASvG"
    b"9JbgUl45RhH+ri0jZ2gRilDSi28qaEbLnLmmG3DQKe6PdKnRX/2d6xIk+23lliXXWdfm8DGemUG6CuBWXiGgTZo0E7znmepF0ZNSyekAmp4Mt9go"
    b"wpKlneaCalICCNuge6QIGn/bkKHmgkmij4pP4hpKuwJCi75zuJG97ayxTrWIcLlmA22dlVlqNvbLgfDlsxVCTZtBJ5sRPLcZ9AW4BQjFFsyfGNb1"
    b"CxweeY+AL2/hkOEJkIDL+qKPOfzSct9jzJMM1JpWfOyvmRkj6p4So220qRgzkS/FgsVcD9s5HPOqlYBMLs8gIWEicUznOJ8B09SJ4zo73neUXMI7"
    b"GvhBX0R5c3EFrDSimqBHZGUI/hLTTeC3meaaZ5VFseQGMkI7h/ptUi0ajoqYp2ghOD+f8m+6gHk81ZBhM62uQQOvGNZjnMc+ps6vayV+TzETlOb1"
    b"Ui99WZgxK+B1CTcrkeZq1mpUjKV+P7SjjnEvZv6TI4rHOf217pIwBgkn5FA/jrhvENJ11meGAwfUx87KpuqnKMJuq/ttxdv2u9+IxzO09uxzlD0O"
    b"X56/ePLZq5euo+HeGxzqEQYAz6iq2WwAcyR3d+aVh6dVgMttgGzXkI9PZERcEwBK+4HVqUKiz79uUBAHlnTqdLDLFxEpvUHthtozaRct1etE/AlU"
    b"ZPZknDPyysY5O3jCnk+GDRwJ22TvJ5aad0c9wPNkR+WRwP/yjBD9fHJ1C3vJkura0tQGuU0QiWcf8Nq7WhHBfgR8iO1gSQgxTKpGi2hN5x7t7zWE"
    b"xh15LCxrfVv2GnF1SMzEC97dJmON8+kXrKuMRS3KktNmBuMv/uJI8U2vlvynDye1vZCUy+279saR8tzI+jF0BwdmxQMKrqw2d7DiEyYqcMbRXrLp"
    b"GJFz7O8R2CEPCJbERHSSQqLz3smR3AYIv1C5cnpydLkcX52+93+4Pd0A"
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
