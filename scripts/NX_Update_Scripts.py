# -*- coding: utf-8 -*-
# NX_Update_Scripts.py
# SCRIPT_VERSION: V1.21
"""
Апдейтер NX / Designcenter для Windows: GitHub manifest или папка обновлений.

При открытии WebView2 сам запрашивает проверку каталога у журнала; Применить выбранное — только
выбранные исходники. Каталог ограничивает список и для режима folder. SHA-256, внутренняя версия и постоянное имя проверяются
до записи. Новые скрипты не отмечены автоматически. Местные правки и файлы
без подтверждённого происхождения требуют ручного выбора.

Настройки: NX_Update_Scripts.ini рядом с журналом. Старые [Paths] и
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

SCRIPT_VERSION = "V1.21"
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


def config_parser(raw=None):
    parser = configparser.ConfigParser(interpolation=None, delimiters=('=',),
                                       inline_comment_prefixes=None, strict=True)
    parser.optionxform = str
    if raw is not None:
        if len(raw) > MAX_CONFIG_SIZE:
            raise ValueError('INI превышает 256 КБ')
        try:
            text = raw.decode('utf-16') if raw.startswith((b'\xff\xfe', b'\xfe\xff')) else raw.decode('utf-8-sig')
        except UnicodeDecodeError:
            text = raw.decode('cp1251')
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


def load_settings(script_path):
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
        for key in ('working_folder',):
            if key not in paths:
                raise ValueError('В разделе [Paths] нужен параметр ' + key)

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
        settings.update(working_folder=resolve_setting_path(paths['working_folder'], folder),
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


def save_settings(settings):
    payload = settings_payload(settings)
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


def internal_info(path, raw):
    identity = script_identity(path)
    if not identity:
        raise ValueError('Неподдерживаемое расширение: ' + path)
    payload, meta, dirty = unpack_script(raw)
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
    self_path = os.path.abspath(self_path or __file__)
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
                info = internal_info(path, before)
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

    def fresh(self):
        cfg = load_settings(self.path)
        raw = live_scan(cfg, self.cancelled, self.fetch, self.path)
        check_cancelled(self.cancelled)
        return cfg, {(r.get('remote') or r['catalog'])['id']: r for r in raw}

    def refresh(self):
        self.rows = {}
        self.settings, self.rows = self.fresh()
        self.epoch += 1
        return dict(type='state',phase='ready',epoch=self.epoch, folder=self.settings['source_type']=='folder',
                    rows=[browser_row(r,i) for i,r in enumerate(self.rows.values())])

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
    b"eNqkvFnO49i2Jvb+j+KvfHDdW4o8FCWxO/eegtmTYit2IvlywZ4U+76xH8oeg589BxsowLBhewqnpuCReOuPyDyZeW4V3AgRkLjJvdbaq/nWt4hA"
    b"/PO/idto2rvkM5/q6t9//PO/+fnnT9X9tLs4mJJPMxqKbho//9tPwVLkz6KZkiENouTz55/Bs+8tn1XQZH/5aZh/+gQ7gp+DKEqa6S8/NUn7y0rX"
    b"/bwkw1i0zV9++pd/cVjDFDX1X/7lN7eDecrb4X2XtC1BM8DNt/gkiMFXnUzBZ5QHw5gAufOU/oz/9MtyE9TJX35aimTt2mH66TNqgYVv9WsRT/lf"
    b"4mQpouTnr4tvRVNMRVD9PEZBlfwF/vbLrp/TYvpL1AITfxWbT1P3c9LPxfKXn+jvIn82k2geimn/WW+rItp/oytO0mCupp/HIfr8t03bJP/2nz7H"
    b"L8d9Xxrz4IKgPz+o1M8wTJG2kuwn+cxkRDFdSGqsoOG0ZEsIbcQil8OTWv/yljDtVfJdwNyMQZr8XDRV8SW8qLOvG2///fmfPlNgyG+vgWFNEv3e"
    b"njZ8/XEpDMbkZ3CkXxfSdqhB/CYQqB9rf/Bz1FbtAPyXJ3Xym/O3TbV/VkWWT+/np2Kqkn//1//xr//TX//3v/4ff/2f//q//fU/gl//y1//4+d/"
    b"+u/++r/+p/8Afv6f/+m/f996J9r/9R/+h8/fJMWP61/S4J+h7+I+/vnLHf8e+ncfdNvtw1vZ5+UMo59WnnyK77T81If2fcZP8iuZxs9/eEdx/DME"
    b"ZcWUz+GforaGhrEeoa8s/sePDysvxk8OnOLTbNNpDYbkEyyA4CbNmMSfcxMDqROQb4ryp9YlzfeH5e8PfPt0vif1J/wn+E/fhf3Y+xYTtV0BhIRJ"
    b"1a7fPoMmfi8G1dh+BktQVEFYJZ8rMOwz+OTIx2cw/fnjF3tboOod0x/S/tQO2cfHx8//3z8fXwfQWfWT01TrUxZpVjXZ39r/+fPnBf3kknCYg2EH"
    b"nj1j/78UfugGSyqUzH6845O14OCfbfrlzL9z5Oc/aJz8j59v908tSPuinqs39qztUMWgdJMPUMbAjV0Nsu0tBaQh8F87BFOxJF/Z/9l9j/347UvE"
    b"3L3r+kvb191oSIJ3Vn8kKcjx6cuUIAripC6ir9CAusrmAqiOgPC6nt9IkYzfwwYEAukLsAOEKh2S5L368Y4RuAJlAcwsATB+rnkR5V/6xs862EHk"
    b"P0HhDyAHvoJfv4WAC/BkFwxTA3yfF93HVwq0wNJh/NPHl7OAM0CegKwZvw7wazp+lwysAYJnsPANuGqOi/ePuo2LtPiu6QNoBCcZinCe3ruAwaA6"
    b"A5CbbZO9v4HQ/cvZTTt9jm0FcnR/L9ZjUi3J+Kd3RX18KfsGjI0qoOO9sdk/QTkUy3envw8N7kdB8zYnBKVSvQ1J6jCJY/DrD1YAu6B2+K7te9ID"
    b"ceMvRffDvcDVeTB93RqSMRmAtz7euDP+au372G9r/2jIl80/HPR29t/uj98+8nYF6TN8GfsWAuwdkioJ/lbib41fIfj8aoQgOX6pvC9fDO9GMCRf"
    b"2QfS52+BAGsBCOcvOPGb+o9bYPVbGWhu1f4Bnv3yXxvNX1K+8vGtfny7dvrV9vYLborhtwcAWcGwnKiKFsBH8+On3+HVT8CGFKTO25q3GNAh3+an"
    b"RQX0/3rK7/H9/BU4PwQQh2T4h/Ef/zXb3w6MwM4BpE0dDOU7fCOoqSh/u6P4Su6P74kBFLbzANjAl8JvIA8KEODxB2f4isSPI3+VHzjKT8aPyH5H"
    b"ADWof3eGt5e+h3zskuhHTn9X/hmk03c4/oh+7QAjEPwVGHCWt3QNLBdNUP0CbX/0zxs5ku8NDrjp99APCr8DPe8rh8aP32bvH/33+av/3jqVX4rv"
    b"X9H5h6qpAeS8pQXxV01N7Tdwt0omcPHt410fcwgwaJrfC4Bh/YIV77z4Api2ehOv7/ma/jjQr0Z/X/n4owu+vRUC9tRkb6HvFh98zzSw/EbJXzLw"
    b"98542/7RJOtn0izF0DZvH78P+723/v0RxyJr3jWWvNUk71+gqDMAj/X795REeVMA2vWxAgYFogjUfy+4Dkhpv472RSd+8fiPcP3OJqBeZw1FNN9E"
    b"4fO/+qQ1lflRFHoy1MX41ctAfgK5CTgc0A76PAClL8x+tw2Axlny7Rejf6huwwkUMfDCR/Du2b969ne6vzbN757/xtz929eTAHeTL4FfqPcDhfff"
    b"Q9/3FgKQtfodSIO6+/XyiyiMv1X78Te1ICO+OM0Ph6TtuzG8Qwa8FRfvRB7//PEB/+OnmhTfEezvQtm0wy8ZU4DIF2AfQNsZZMjfkucbKOjPXzMH"
    b"bPhjUoPi/qWn/egYQFZSpSAol3/8L+/8Vx36i7RfOsf/m37x7Q8NIwkAOrwD8vFOIRDM740TMIQl+fwbVgA4Bgj3vaX/Bu++MB7A3vdW9guwxZ8/"
    b"/PlGnwns+TkA/RPURbJNv6BdPtdB8zOA8viLzL2nlXdNtMPbmV8WdMDQbijeZKYGRoLK+Nvjb1r95utAWlLF49cx3/veCoCIEPgTELHvSP677t2O"
    b"yS97frRfgPIFAOv3PPM3tALZOoDoXEFqtH8XlP98TMC2rzu/w+mPN05/bxfAnPEz2TrgvWL6fJczmAHetfSbAvxReb9YErUD6OfdO2FBlf0RRX80"
    b"FfAEiP4PaH7PE+/O+a6LH5kP3Fh/OeRt8btFvEG6e/OE5jeA8T70u2Pe/vGLETQ/zP5x2n8FwH+03B8zw2+e/V0dvokcqOAf7OGLhXxnhXX7LvGk"
    b"icG8kbxlBTGgGlPx1Ub3jz+6HTy6RUn3Vc5BVDbtCnI/S3546Qf8gef+ZsfHv2bz9xT+ndHD9zL5zh7+GJ6Pv4UH+Ab57ps/4NuvcARE/Q2cvv1r"
    b"LejbRz2PX574bcmCOACSBAL395TiOwh+bfruwt911z9ysN/W5ed/jnt9/D/lXp//Ge718Tfu9ccuY727jEq+W8vvp7owAYj5Fj6DZHgfaWkLQOjT"
    b"3zbkX1DnF3R+c9ePtzWg3t9UTjRpmRQV1viwBPb7OGZqnPUkDfZTND91Q3NEhmU+fyJNcP3Tt8+nCCZh2/oETxikanlgPvgkVe9TElXm2wfrgkHL"
    b"ND8141NUdFlkmW+fokrLNiOq/CcF9qnae+BTRAsItbSvrT9EiSzYx30AW2gBXJKUKIuW9+2TEy31LZMDQslPnTQskbZl0vjUbUPXwNxIqgwQq4oq"
    b"ZwAtrMKq1gewitZ0zxB5wfoGNllg8dunZZAMq5CG9O1toQaObHx+PfInYCWQ8ck67NsDAinLn+Dux68yPgVNZsDTFAusJ8Eg+d0cYP2X/759MqRC"
    b"8qz5N7nvx76f4ONvHnhv4FmVNUj526eps7T4/gFcJxosbX35CrgbHF7+shBwCpN92GABPPfxQwWIgcB+qQA2k+AP/U6Nz68Tq+CEbzmWZli/mvIU"
    b"TfbbJ2mIJjDhgzM0YO47hGDHO+g2cOE7XuoPe99hea/9fUKAp967P74fkGFJGQg032b83bN/+vh30Md//fUm6P1+7r/58asGjeHPP5nU91ckP/3T"
    b"91dF71cpf27eVLD6vrImb4j5M3w+fxLn8/c1UKNdFex/Hteg+6dxiP48D9U//PT1iul9H1rbNL380/slEnr7Fp8JXslIinx/5J0kKfv9i7rR7+uV"
    b"I0mW/C99+NZP+Ju0G9ThRAwhOiVnFpcSshyfsqsb7zGE5bCcndm35p7RnFoQI/vIpCycyCxgbfqWaSRD0w1zo9RMLEmE9Cia5PLiJrSPh0LB03H4"
    b"HL1Qi47NVybku0cXj49M6bsRlrHhSjLqNSkjuTPjq/NiltjYKnN1rctNSJhiGXQH06H3R7cK//Xi0SPMZzITA+eZQlDL8Wh9TqXOD2B+YpVrLiSF"
    b"UfCWJjAqOz3huctrYmNwLx0j/IZsplZVIqr45zCjAlRzH+HI6+VD8qpHz1xdwnOcRbhIzUSh3n1dfMUtuxON7EOgDfbA3yrdHyVe3DFCPC9X+6D8"
    b"iTAVdO+ju7xL6bPNOp62lJwTpm17YLfkVLhpXZX9vVDDRPJvkhyl1M6HDVdMpy4dmltbtjNUwce8H0zITq1Ym6bLyJmZDmpQsoX5Ust9Vl0xf12M"
    b"KcMFlwvusKDU0cw7JzPBaZteobC/qmSvPDCctcu8Lh1KVUsxQdGA8y43lkO47S7Vi5fLiT+fcBiTEoEBcORoselb7LnezsjK79dCHEk7PafEpeoJ"
    b"hYCWBVqgNMS1AN+d3jo3s3hpLL7aE6adl0IdiaIxKNPsmRR7iXdpPjcuOhDEHX1tEHyJTDseo3sHSRt/fViY4UGEya4aFWYPtE087HkQwWOBcMZ1"
    b"0gsCfHgoTghn+r47kFNhD2NCvfY19pc+qb3XjshPymAfDD1n+S0Ti3yfJZZdb/0gs9ku1BRt3G81KpecfREVR/MlsRALT2MfibLl29OiclN6tYlf"
    b"GLIgS4xIzESBU48sy73HQ2RZybO3B2e7zJPpoSCYz4F6DPNUX5YYwx08CpMlvBJ6OD/9U4Rv6C4VOrlcIgEyXfEYVwjluB65wxQ9lMaY19TcmBm/"
    b"VtSd3Fi242Wy41a7vzAUT6v8S1297AZTIW605ZOlstroyL3joRV/4bsmbEeDVajHM/dstS28kZ5b4y2AKJxjSSqp0CyvliO9LK6vCqXLMv3VzPqg"
    b"HMjTYm5oSLSoW0QHbkjENM/YtAztalUBenK8S1EWZH6naOHB5o9Tyl5RCCrvLP2wO0gLqziam2VREGUpCWlwcYiDa4MNPJZeo7sROp5TV4/NVIpk"
    b"Don5uWV1gRti1eWKhVxJDkMbaSz8s64T6XJCTtWBqpJieY64cWXueXk5N9B9y0p6sJ+4kJFC6i/ICmIeJe1FZFfuyfo6l1JcanZa40J9077cbUlD"
    b"rRmx0Va6Sbvf6ce4t4V+ShYNcIxGdhaoX6JTf6Vfna1FpDaSenuWFEbjz2WP4KRWvdRq4jSeumbws7wS5OO0mbiGQ+llCs8Sp1GZpCm+DNu3VU0U"
    b"b9vGhWChJx/dfZMHO1kKSy16aeZwdM6Cdk0q05kuZ+jgGkq+J+Z2MT2D0cSN73UbN7K7PnM4chLqhSbbqiWf575rVNhve2dPAgpH79YaZMSiXU72"
    b"zcK1Pr4hBo3rsJUxpLG5yD1PyQxW0AY3aMhZmv58pT2YqpHxwsbc81n06K15sHIQujn0RFnZG5izxKtQvON6M0NC2l1kEzr5b3pR2d7doLsTNGr1"
    b"g5BE7ILZfi4FgaNiUIIlTAc1p/i0XLGGtaB7XTWnKJfP1whm08CnovHwaTGC+kQyzN7N204eDZ/fGofOPC0u5ZdFwjaG3DEz54ceR0jWftLnW64a"
    b"0v0u16VreSzb1g98OJ1nph3YQe6vyNRXKeZCNnt5DtFI3q2OsC/TCc7kwD4rfeD4N3g7RQ/lQZUkc7/Pj+eDtH2ktwOYYebHSWxI4e4H56CUBDHy"
    b"PdQnPA9fOSk2YelS94bSM0/b6Qe7CZ+RggYYjR7q0KMofQPft3F8ebvevvYC1V9JelQdYbjbBiMEvzeiOa5nkVYEtrtsF30l0BC2fcowi2q1R3NS"
    b"eG8y0ZrNcAaCCGKom/R6mufSQTSSer2yId6B71yI73uyxTkKI4OXvjAQdpivuel2a7gJyGOVrNC3j+l62XVfRH0HmXKf5Cb2MZNMDqUEDE9Lfwya"
    b"hvHu1AgQL6ZkI1MdQ/Pe1TU14o5frTPijMc0PAG25xdMO3KSGzDlYizpSCW6OGxqg6zCC41Ix+7OnYEsAJCHViPqa6AtDQRjmNO4tl7aiOhNSNuQ"
    b"yBFj+VAIy1mD5LTORsIG8JBfYdGriIeZMms8qXN+rqD9odPy2NMlFpBjxqzeVvB4Sm1d2C3kYJLXTTak+XpqXpBgWnPu1V5XDXYCixLsZ/aIW6fr"
    b"PKS6aIVUyObdUzHg1fBU2e4zuQ+wc7Xia9GcyE0r+eiWVyxpcpQsnG7EEcTzye9ojTnuD4mOcXQPIJ22XVSzs/S2Sk+piFFiK8Xg3iU4RfRe79LF"
    b"cj/q8xxaJxtuDRoJJNCZblXmnq7VOdUZP0tpRN/vpUPThiwtc4TZ6R2JhtnCckbxPHE1QN94kXmHa5dzul7WTKvN9BbO/fVJF3AwytcJQLvcei4f"
    b"WKVh7xMpz3gKT9hUVSqXX083xD8lT3EqM7s06Y5ly4hA+SDBWWZnYoFYm4dtsWlxF8q7hCLXqKqhh1ejNXNcZSjZRh4V+XIOj8t+IGGGNK+xOQQh"
    b"j5D9RWuPtbhcOJ7OOVqbYWIA9QTHUzd7qpuSDk8KECQei+0WA6dDx3J+4MyV1fyML/JQdawXnVqKhL5UUbdkVlwz0tt4riZpQCxrgwQzyizR/Dg+"
    b"KyaOLsxuK+JFGpkdHVmJH2m5HikV94KIXXeAY7F7z/nGb+c2y113A9+WUbKsRu2rhhvajh+0VNiKF51znj2J1KyxmToy8Bpp95YVKdBUOPW5PPEA"
    b"qp4GHnXNOgeVc4WZU3Zx9RDxnofCZSy2PlLKVgqSnI4SfzAnrJEZmrxWw+1VYI9z3xCGo6dbpUudgl/OSCerkjMfLtUU986q+gz249S3oUDRn9Gi"
    b"cdpMufHOnG62TvbX62zGpyokJrwY7CwXuSFbcYZcmejBSO7DIdGtIDHAMa9rDP4G10I4FXpL71e4KNCcfaxH6Z0M7dyp4tCpSuo/krtDxxXLTmfo"
    b"hJnuclbHi+Ld6C5L6mjgX3cJwwts4bdtqTWNCQLvGQa1fn809ykTJ2gYIwfDE1o/KzD/engx0/u5WFnnp7klfAl1z4fFG3KPnLrBiH2Mla4tKkDC"
    b"XceThaYDWqxo2utJxcBly3anTrxlUWdq0laoByf2hWK0rgfjUfGObI+oXlltLCAG58ur3tG7L4tT47j1xSQns6FPHGJNjOE+bBvftijnuuyeKyWi"
    b"m6AL4IF8Eexjhxq3Aht6d7v7/UDzzo7WKVc4jmHyjqPMu080wvoKLNl5PR9pDuUSmm2Lc3Vs0vXvkl11z+uidAb3WBsec9AMv+a5vIpFG4lFHSAS"
    b"hVts31CRUdxVGhcPzooV+oI9+9RORqScXk281MVo1/XEODvlyDZvMJjDeQCtbIG0sqlqUQiepptWXefLiTpGDF+EEaMgWzKCjClPHl1SDPe4T7mm"
    b"R14kpKPtKoJrhDIk+04GafcJwhKAh4p1j11lsOk5kJ08hTTXwU7F0NxRkw5ZP1vI/Cppoyejt4sYv0r3XrY36QUYZNdpENGJ50DmQBNRr8xjq0NP"
    b"G16kBWGEqgUJ9Uxx/H6J16qY2CrDhzNLu69E7FdLKm1mDeQMNlsBmqXFg67ZA76/IKlNa3Jx3VCGT3hDN0iCvHDiUox6VjIx7pcqMiNpXftKGuR8"
    b"P0+R2wS7p6JutWKqekNde6lyMLeUDpgTV9Q99rHQ8FSAo1mlZ9N/OgvhO5Z5Kk+lcyAmNiAwY95Ayz3P+2XsEvfGyHnRnNlb6dw12X+Dgm/fkPBm"
    b"prnXwqjjR43Azq1HrWDIsSEZs8qY24z+Su7Ns1IH494/GO+mt0dG3uYXeRqrC6uNA6/yYSgE+DGxk81fn/XMnXe4JcB8oD1NIQgALfSqYljo+iEm"
    b"5fl0xH01Hy3RMqCPAmPEw7f8YZpJqSzO7H6+7z3a0+gTMXPplU/ymo5HZcDzda9tMZe8PXttfv+4vRS+EC+0GmWkqE6j5QAmCAW2h0s7A5d+cfce"
    b"6ug/S7FVsSKjbI/XCACHxPAoiauvBnBveiPal2UMj+jTR0eJvUDRVVp9MD9kLG7cSpw8n1v0dGKZSyXHqRyveIW3xpkDQ+vzPDzQu8JMjTrEtfoi"
    b"eubFIwXIsgjjsJEaxEeYayascJN7QbILFNRcS3F7Mi/iy9fDqU9g5XoJG8NKCcAAxWBTb+UdsTQwLHlDkU3SehLgAHCFpSmTMw9AyVfxem8fkxMg"
    b"m4IIJ+9qjpfJamajfcJCNau9sLmSR7HTTRIWyqhJZAjOiYMP3R2TZvi4QfGmQ08GvymAiOdxgYK8KpzqAZu1clNDxuog7wSAjXketeuPYYcqzbZQ"
    b"RbH59wYnwbAI7Yp66Z/UK0rMS8e0p3KozvfFwwJ3gUX52hw6ZouRTp2hjrvGlAQlgQxNBJdVJ+WubbKDc0UMOG2IjBnohRdtuowWb1+S+HVlpXb1"
    b"LxDtLulgq5jlIugdPbnOHurKNRlc6CjjQzzcxEa5MB3W0wzVWbTkPVrqifNKLROyx1EFdLndpztzaBPNnoPHPN+fx+nGwPZQvAwFQo0VdiW8CloI"
    b"b0ypkswgoTOLQs+ShECXJ3TuZjXsTRej5r2zh62rzmfcFQw1BZBrt6/5oTeKpfG1EnSwQEH4RUUIhrfVsWGueLA3E24bdoy8ao+wbF4S8B4DU8dx"
    b"oMQ0ccsUs+FwdGkWIaJ5AKzvIsygDeuyE2angD41GLclFMaSnbfaYgNCn05WKVVYenHOJ9x35wvkAfcf58vUEy3Y3hBzx5mxzmtncmpO7FrBd/zk"
    b"l08TN7CI0AQsAnPbFGlLe3boxtbikyNTg7OzneiekC7HteCAL6pnl9EzkM57tXa+eT6rR3efOtybzknjFyzk+Vhi8jOgKm09aPFwJGcbdlRbDU02"
    b"Q8cGxtfJOHj80bPdlKsqCUMLzm9Un99NVA3ZUkP3GSXQM0zEOG/dK93Z5CnFkPQoIRrLTtPVfa6XrcVR/Ci0ozoT2p1JqE64u4/KKQScbR6Q7LQa"
    b"Fsmr7avl1YGK8rLd23ZP6P2+H68h3KIJpnd34qdQTsFYEwgtcU/43kDw7ZSo+Z4U4aXnJA6uZLEcQVYkNSsig09U9zufnG+8HZz56w31ZeHJpbIM"
    b"ivNKw1BhunRGqcz67DjCePi1BJdwO8Sz8YpxzwEzf+hV84xeMTTh5CdwHx5XdmMhgJWhs9mzGHLptVDmyL435zsgeelQQvZ6rsMmP93cRt98S8uO"
    b"K8TdoLx0YkRcNixjCyeYtkvqyIt3eyyvlETkq+am8rWyorAshMmJdqjPoTGL3QQV54pEBM87+Au8jDqtnhCVYo/q3jxlNSTGUArpJtVWhoAjbfCM"
    b"iunD3qBXpCgfUHo6o+kNE46Ld06h/jzEJpHE9Fl/iHFMe6GiOPokt48jJdBxCL2OkLURC64P90GQYJKHY0DH9SeLdTJN4tAZXdL4tSKJseT3wcB7"
    b"0myouxvc51t8ZVJejmuSYbACIY8080o0YUZHDncmKGHIxFlH3P2rpCtzQihSc2zD9rqulcNwSxIrfqrFSKM+dsS2hXQTHd9/NjZSVPPzdVPGZ3o3"
    b"DZpA4xm7XkaqksK+O8ry9TC7mwHF5cxNYH4vwAjd7OxenTr3MnPbmPlmjbZRVFYBPrwSnMvFTgKt8DIy2ml0d4kipNa1zwUmDhgHO/46N8/+2G8j"
    b"hab0y1QeOiDUObJ067TDs2flLen2CX3mb6pYGQ6Y3u8uHIfIeXf2e+TeyIKTCNchkrzZIFgQIUcZF/MuQpuXXtC8aUrXnnO/yYveIQc5cvriquTa"
    b"VVdWPVlhXn1c8bAaagCuGFvZxoW7kvrsp3vBoU3BjmxAKYs8UICEHJVVmgFkLgOliy7IJf7ON5dWvd7uUEDa2x0S+jMfETMHMnC5s0UDyKLuXW6O"
    b"QnCuhsJTfC92I1gPK91uJGLdmUv6aguhtJ9UOgsA7fPuRp4tc1hFguKxopYufvzI9fSpaqRwu3s5yBW2L+M0DyQvXHemd1j2fJyyIaVImiWJwnu/"
    b"gRVzWUG2erZXB3++TMuPeku0d1h9pRwt+cnN9LXraxMgkBYnzFBYwPaJhOUgxY9OYnMQtA1mIV4+4QguPwYnqRdz3aYRX3NmmZnluJ4f4otWU4Va"
    b"xlNX5ZnO4bfmheU8g0M6ysyv86s4g1bB9GD2kBODViqpWV21MPVwU8fyNh0Lv0d6QN7qK+xRS4S8JC3ZprIWTnH7MI6z4i4iUrbL0LtQB+gXJCMN"
    b"UoX8IuwADR7PlPBGuc+wSm/8LWX5R185abSE+aIXYXRUt3DfK9SyjScxKM8daedXPLldoJRlxuFXYM2kwZhPzCtGdQB+smMahKvFRUbmB5z5OEmX"
    b"Y0n2WxOZVaUz4hHWj4QMMU1dDv9+gFGGxipZeLXHg9FFvbo7nE2fSzc/Ebxn8SVnOSH+GDWmh0fJj6cIdexLHePbfWPDTce1467lqMvHB8kLnffS"
    b"9guMDNZlRNgb0tjDs9UzFSlAodmpfaUXvo4uauOd8PC0oNi0ondc8eiT9aBRWWWyVJNQbZ/nkM2qMoMtZp0WA8kTTU/OQvMKuyomn7QIWj3PV4UF"
    b"SWBS5DKqm1q3T/NDX3PLueIULj3dFBosP81nrQ0F6/lCVeRmW9MOpgA8OIW5AY/52I7F4t+EkgvtChMVMO4djavoNwG2DqxQcayQvNS6Qslxk1kL"
    b"5SxS0yE1DcvHhXBrzgeQvk6B3Z/rxj1fUSTp7WE8S/sZU2NieXb6XtFmrfaBx0aH40sIpwEiBmoV7aJ4iwkyvVeMYjIuNxE6YkHi63K7EmKgzxh7"
    b"mrATy1IVfnmG55ocGHdHL/dXVRJH2TjDhdjr5qGqJYoIMbJUA08VbYyuYB4tjHFaZN709dE7GxZXumXhT+3oqypMnD2Yw+YYmYULcpbobXDsqAmm"
    b"0uesCZGbcxZwc5zQQRU6iN443iQVz7yUAooInGEpBYfKrnYtUU0mB3nBqfozP4vIfXqtTLhPoNpLOObTw4+Npz+eWu3U91iFgmGhgQQqeLr17hYT"
    b"t5c7Sb80hcKhPHtk4qpkpvhouU2sSReuOcV69DbySBsAArajOEvdMxHFxLGtgUax16+9dp6dZyGmmkV0CngY0vDwTve+0TklRmbnhy0/dxTl4vvg"
    b"G9LiGHLBnb3Be7lbfWXukTMuun0L/cjuzZoP78lNq92g2dRzdT68sjTEdt1E4+r4+eVsBXJ5OIO2iY967QoacS4K+jSMwUgfRHeq7UwbnmNSHqNS"
    b"ux57wMS1TXMak0cqvT4LTO7u3nXw/eZclCCY/Ya5kYqORImqGYZdK3+R1cIhvQUzTz2bMxfGmPMobeH8gWf2FgcrU6fPC5fw9zg8vHt7t/ncGKrk"
    b"SUMapmRjDVp/xcWkv7aJ2reyalPHEhgDvr6eL2e1kOOUvpD8Ps/JoW+IyyRr86IFGE8Wa8Oj+0ncNdTyH7wIZ976lKu5taoLdCReGLBnxFGpLB/I"
    b"QuQlWve9rYrHdWs2ZGf5p/o0esdUk3othjOzCJHARfTJCY9r1ML7aUpuDGa6t3FIoG7d50AckYg3IoMyd5ad8Ya8H30M+ZXDGRHeiJT0WErXR4++"
    b"uikBfbleejRiTplwvtDR6hyUETU4riLL+Xx5wLJZYK+Vdxgq60f6pdaU5wRqzd+eudyrmQ8m5evkSWIIxv2wnNKpkZiXokMRzvImbK9XfJMpJkQd"
    b"PXzlq0eqp8cUqn28IDB1RPr8esS2MBELGUDXlQngwDyug5HVr+jFXQm/vFdKgWbHzb7yr+s9KYlnopCNFIcmw1KzBl+DMdoePtLedCoBg1RJ3NED"
    b"24R9j6fJu0k8xDSMxLJ0492Ghwf314YXdgRlEOL+eOS+BhvGGlqXSPRq8rFbsy2CKdXJLnkwMNGaV/vYiJeHDSvCi3tIJ012+VzFlU3pfVp7FZtF"
    b"nJiS95T7GQWNcmxrpowOcdM8hatgnZdkotq7JVKJ1GoNFYyrvDGqzvO6O0RwVGmbKCvq33IqUyR7lOEkFZ2Iv+teCxqkux+bxG7Pm3qHj+VZaYiA"
    b"eSnAX9yj1BtFcT3ko9DJgm2sPQV8ASjlS+EAoRxHZp77LXLhk86FMSM3sDRs3uJdudepv+N6SAejm00hNbesFRUicXu/Yueaa0gR7XLSMEsJoxd8"
    b"hZ3Ngq08i3HIDEutpGg8dOSxhYOnGiq3Uw/dLkmyucEuR0/s7qkP8qlA5+cmX8DYgMTYaymOHHFqeFaDhffhCSTvfOsJAdqEcQEz+TW64UJCPDcV"
    b"PfU47CaCEx8FmgavM0IlJRXXXiNUaRC9mvWlnNEwLlxn2voDn4nFEVsikiWyXyPpQWSjR7RPRHiACbHzGGeIJaMXcAb4ry9ecv2SY2844bZQ9b6O"
    b"yLeIyCAyLdZp6Iw7gfGRceleKDosWNeFSZW8gvGxdENa4dZVXJrt1de5DULMPufE5cdrBhq1PvITG+fDvO7BzWFg+Fo57lOLL0rqIRjSYuTmrA3f"
    b"X7Qn4at2lz8HkrIwQaSSCkxXc1LTlxsK2wyKQ6wLPR7nk5xgPrQ4RMQN2GNprjoY0rsDrkNBOMNu0J9cCEqWONqe9y26EKtj9xhaT3Qx2o4ZkL6/"
    b"3spleHnaRb25AjHYNZOAxnEcrqjWx9nqmaBeazOvD6hpOfp1ee1QeL5ZBmm0yqLiowrfrpyCXfhrvlkCfeFYQtpg+Mz7p/V5R9fFTpLydCnR05Mx"
    b"PdlKOIKN8b1vAuEehBH7pKMcOe1+LT9xOJCuEKkT9TlpU+kSaN6ebJrQ4lyXTExivzwhAFPqrsDLtHHz5YpRKEH7lxFNiqa94QTB9bfSX9zcOwnX"
    b"s5W/JF9LpdV/ABsy5VhrWrvOKHQnWXS4p+Q2H7NPEFnylIgQ3RehTxMSndjlXBiXkn8oaBs0naVC2qjf4xfULZ71EmRIB3MQ2oUQwgJn67ek0Wy4"
    b"OolYaoAuYnnUU593ieMR6oWE1GVGvDO2veBMUMNb9fJ3wZkK1LY5kc4dm/At9EJSM1HawUxhBiR5Pl1b2xFfzgfMpd6SG+0YL30nzUeMeZYqXprz"
    b"FVGPbs3mIV/Vx50M+riQz04jINVTa8JoX3dfJRr0peXrVWQwWleSiOjgS6wWr0EIY/RCYRZCYOMTap8y5cH1KZvO4XZkz7Z8UvfQP8021TAhWcmb"
    b"gB350/aQrXz4SS2VjSsj7OVoOO+53c8XWel4KXFlnGuGix+sxg0PJkpHjyb3b66v31EBjRO7pRRbejCeQt5GXRMNoGvCQhh+RPwDEc9hN8KpRLLE"
    b"hWxfwoRonLASVL8KmdpX3AQi7wYsbMaB6NoFPWW65D0bXTuIPGd3r6usXcWZCpUmK0YEMoEJxdNZk2n6bva1AkXpQOYBHhLRopc5E8wbjZWEsFwe"
    b"Guycioxv6C0b95HX4sLknmxKcTZ0PaHnp3BieMp/ndoZoR78rt0ZZlD9yTk0+yIftaRLj1K4HTFSUbCgBSJ3k2I7vMdNLzj8BKJM2pSzzTc340Xo"
    b"6o0SQ6xcFWAW5U1YUJT+Jneb1Cb2OUK6FDOwWB40dOAfvF/Aud5bB7uxXB9NK+WRr8cpvgj8FHHBeD+ZdViiuulLBbTsvj2xE3W4V3fiUIIyWTuK"
    b"kKQsa9zfl/bUxY/wGSZq4T6fkUKx98k60EArxyZ+TBaqhBdm6JanIXj5ognsfM6czpkqR5fNeel952VVi38iFjrSCfGOZ3niwfq5zectDx51EWuz"
    b"fnkp4SQPO5tNS3jqpKTyO0HEpgaximW3fHLpro/9QGF24Ox5MIv0PIuIx0587I3WffGLfSaeXZcxk0khmm9niARA4Zb46cPi1TMGeMPjcg7r1w1G"
    b"cpxP5Cq+OJm8Jlsqc9jW+GO6UsrKKFEpUYDHkpmWZUFpCPD5UG4PVCCn3mSlZ5RbpxQ1ynZOWF7VoTUSAh3yrvstEFz8PKq3u9hcs0fE3LrhkbeT"
    b"7KLkY/HzGcIiqOFOzbR5mI8HL23DcwMZWTC9pS/sRe/bNpZudNNyKOznJjmxgRaqQWXbVsukii4iiceH3OLMF3cKuufluOzXY8bkmjN0DcpxF2+I"
    b"CbbUZJrGImTITWZeWHpaH50nPwXnjhUEJlFsQrEKJbFMbPWisK1EyUQZ0241e1ztx/PJk+Z0SfBDpQQpJ3DdU9HbkGAOvfo4yl7rHn86Rd8SPJbc"
    b"uFxFXWEb+2qEBGhYbGsBowwVnJ29GLYQ1R+ih9ci2fHchbVIJFtTjwCj74In2tHS1VEe1PlZayuOn1ja8Q6hI+EsRq/tVMum6d8XUsuIJicgLmCe"
    b"4gw/14FuYXOUIZo/ByRjYBi0HghripwOaw/G1rteTMgZXrfFWiMscV9PCSdD61miHSxKjOgORjyx/Nm+eM1oPG5FjPBXWusuCYxwLeUuDzQ45+ji"
    b"FRaWYhEYfKyH7u7J0mVVszGzEG6NNW9u+ormWMzz6Iph/nwIZGddaUQtA7HG+fspMWV/ZHLjZrk98J0dznOJCVmfxsx2FLO6YecphE8i64YdNTDn"
    b"23mO+sho7vvV4BFdijfW5wnqFNd7HrqYd01u9N1NNJSn4Ws07rTwqo5FmGlYN65jpq1wOT89gblsEJ6/1GOUF273I58SjrnSbprNXk5X4FJVV3Xj"
    b"fEv3hH6g551o/Wl+0nJaP04QoTNBKZL7zvs0w0vCwdQsxY8nyYpE2YtQ9ZawbERxNP0oaAuxWNk8SwnX63dZ5J/Ptr9YNF2yyiF6vXCWjYTyUVXN"
    b"h0ll2EW95a/wwVZZvhvFYN03QNtk35pFieMAZ4oio3t0+Q3tPY32buiG3/IHU5mdf4q3jur72AMTDIfS8tBzUbzGG3xc7NPpBqaijU2Sx123cSL3"
    b"ESQLro4E78uShPkkENuUziSGaousW+hW7RAGZTzDiPDNgtoOOYnuFTSnQ2flPLtb4i5w7HbP6G1lgMs00Su43asfOabQrHKyFIiFWd6tS4QxB/9l"
    b"OlUYEaPxtDWzJWuzVS5Yb91br+6KoJZRc0YGvX+db1B2hZIhzjoM1eOnf+cLWp3MPa9651Fu3tOZ/HI11JI07mfwFwDLJRp0/UU0l04ZeCJYiVpQ"
    b"Fj1+LWkK41gF+piNKwQ2QG1QZfNG0rLeKoCiMvp9wPqU9pVcDPzUqc3FRuyqt492ztx9zziOY81V1IoVbvQlfIrV9nrd+3Cb+0cbE8/9sDT2KmU6"
    b"Gedd/rqTI/tavaU0NV59ztIDdBmFmWGoeG4ITlSZ8SQRp+ooV7RJM2ot3wm9Jxu0Ac9XlsPN2NBtViF3SGGaR3+dxyk6JafLAWPY3CtUN+Lni3ah"
    b"YPXG4QWYNkH7m8Cnqvdr/BSvVl5jIrM0cyRFGNKk0nQtEh0/uSHEc5DAQrucCl6bxcQ0vfw1x2Kn3KnN4DOFxChdHCK+7693M74Qoa0ySrWiN3ym"
    b"MjqE8XPNgZIufAxrJCO6aJEzqk9Api/Y69qIGejyJZ3op8LUTlExy89Fx8EQsmIh/0BZ6X6chARFl7SUE03viPPNxUmqeF0iXbtfnzaz56JVO6G5"
    b"vqRdvt/102W6iuH9OeqHd26S8jZv22pazbVRkI3AVkmHpPzm1YfR9ec205Pbg8LrHbt1Dp9pyuUJ9V0Gp+vo9d3ONU59ve+Dyh0UXTpZUUWlY+bO"
    b"4PF5GdR+FT6nBjsxLaKBKWcOZ0A1q2bf18hlNpV/2YhEJsszRQWwSuqPUKkPthZYq0nDlmFe5UhrmjYHN/aMBuozTaQgjol1Zgwrth8dhA4wlaXN"
    b"U3TdOx2lJK/xvXVio3ut3WzqmY0htUW6sKGU/rjz8abk9AaYyXI/gkLdTw2Vl0Uo5DOsscgc3yLsmtqsJgxXI4JmAsyI2ZZW3YQaAteQZpDiQzR0"
    b"ZdeXXZKdpQYWHt5pIHtQENSeWhnZNM++2uNT3zBIfhMqB+eep3YLq0ubZiw8EWijpif17i4vLB+gy2ztQ05nmptA98tLVQpi89e1rBtIukqoofT5"
    b"HDkURKNLizJ7SsUbPZ+bdGvYYz+7NLPtqkxfprBSXJ30TOf6HKI7uvMvq1+m8qTQHSEtxgM+NkLbyDt/gpaC8LWSd7XrFeoiwHyT7soIPKTsBnUK"
    b"deoIqXjhRtm4o8/dCoJumSrK1ivzhQRlGVL9E2ZO27UnRuK2PgVBCFnFKmiWBQnPUHFyDvlMVl4eMVEGTRcoy2ZSjM2gxZR8ezgO2bvWcRig0S7j"
    b"UE3Xk90Iftq1k4copzQK3GZiW0t3ISNNUrU7BZUKKeSW6Bv/fASQWOgLq3HG+x+UZBSgLijjxi5N9KUWcHdEJvZuHufNcLFrfHlh0XUa2fgU7NoU"
    b"oqMtugHDna4JKjuHbwN+dqvbM3cvZpq7nw4UUf197ArzuUpG+gBdzU67K6VJzgtMnmiPEw+oTKt55muqgxG/U2AXn0RtRaBrReth+yyueZHZairk"
    b"yCjyLRpBbDttiN1WS9mubWiRm6RfZ7zbtKwurXsJmmNvS0HqvWjB2gWiOre1MhWqVp/5XHFySarb4PnqUKr0aj/3n+p4ExUao0AaSOJNtDhDc8u7"
    b"aVYd7xTH/rJhWsGg83b2+0IY9VezJDSHXUs/IG7wc8bsy7y0XjpzQsN3Et124uba3jm4wZJOFboFq/LzHNsv436irnyxJnyzM9ITNCuX77abSk26"
    b"DTiDAZsqrkfwPbmUNBc8kiMZN11DEPn6MkwYuxRVQlTAC8bp4Vslv/EDHwR8M6Baa8SD0qHWjTzTlQRkKw7Mq1Stm7/o3iTlBqAvYhHsXEkRcbuW"
    b"S6JysrsEkoMsLtcZa9GzvXRfJGfXKRfMlzL/BSl4klln2qg9iPYKmgMzwKV3HBmPou5aDHYzLgtgls4SDvKiFzfOAC1AGh7pyUa1PtsSHrcEs+iH"
    b"Xjpm1OOFIJ4fzhhofSPJL67g+/Jk+zvdQIhqxankcI59cc7wPV0yG59HxzG5ILeQen+hESOoyuVlQKt2RpgOmzjbJE6I1x6BHU7wRB/Rzl5xaDlf"
    b"rlfm1OdK+ngS6ahOkLSiCnpSNEh0Y0VXA+7qmegJh+cA3MS2Y4DgPgjljIJUjwxO2K0eFyx7WojTxboDO4ni1WLujqmPmo4bcLTM8a/rk3oK+3hk"
    b"541s+nYaB9DAHudqNhGCuncEcfbDtJcCnirEKs6189ya20MwaPSIaahB9ytl80J66L69KQGJDbWajjeG3ipS793XyslIQHb91XrBz4VdkriZzaHA"
    b"8katNgoZzuL2wtzrzVSNE3NpeQXOiVLtE+OWMNAUbrEhLPb7VWfPXCj2Ysv6lHmT/lBeK17bF85vnxnuOlmiaQMKaSH1OPhjuZpmLMyxDfK6dlzp"
    b"ErjUAh2YfsDMNmLqbqx5sKGtgQHRHUuGc9kI7DhdUGc5p9nwKI/IF4QZJ/ocStMLaYlBEJKuKObiLCpMGREOL1J1LholSrW9xSga047eBtjQocja"
    b"Gjmq0fJVp8n1DbB85ETaHLIuolPQuX2n27rj8si0qBOl2+TcheJJr1++k1nhLD7ZpxXwde3HoTYe/FwfoSRUVrBdjU3Fywk6XqwQpOoS9K/dtvGg"
    b"MoXjZAvMKs5sbqvso3QYY2SriI9nBIZpVLguVPyQYKvonkpdZaByuKKjJOtp75RdP8QTGT21kxLYTm90FucaMWTkNJhcHXfJXYl58MWmGJs339n9"
    b"UWhMd95k9hDtddZmlNtfRPEIWem8n2JVYIWckeFsYOWRr+oz8ux9MXBKmhnDWn8msQkfTYLTaQC7TMUhsYQvtNO8MnF7vl66VfnGalvmWHjX2jPM"
    b"JdaGQCz6nQSwoaRRpBvDDatSfO3cBH0I8306jv70zLTz2M1ldF8t7tELVkTE9lmiH4LtXruJRHwFu8eroW2srl5Ot+E+LPyIV6oCT8AkfGtcMQCz"
    b"YiDgDllG9mm5zjxXWU2VFcgJ0FoOHZ+gpq01h1+SPDGa2nQjyjv9TUY6sjinCeMIq0RrOVnSIGEvmSbcbTkfJASHetS8xesjIPfNQV2R80PBWffd"
    b"qRsRsZYCdhyU87iIKZT5WWh4Odsmc7Y3MhLq5JErdy9ko0t1KPTD5uYoB98tDimA9Jusn8Q1T8kNUay3a7VyeWteQhzzPbbAkdGkxFCImMxn2qkP"
    b"GFstGD1PQTbzTJRemVpvXhtyvmPcVkzmtfMTUx15OEk0xeBlDoqdYaFQLFRfaSTrBGGYe1jhp5wl66NBcav2Jj44X119aw1zSrE7F7T4djucysHc"
    b"AeUX7v56sq2w4m5zCWm5dSuDstFsj8yKeV6MVNZ0lq+FENtNj5HIkJtx+NkUBay/TIJvovk2NjaOJn20dRbyEB50fO9nm4EUdDHJaQEQ6r5iUkjU"
    b"cBzPTjbB3eNGv64e5b4EfPZdlKtz8hLnc09rMO8WLDKYL78hM16he9N0bLeUZ9TUKOpcTBSqil03tZlUxKkh8LpCr8N0rZGSvSgPgcVVuwmUuvcX"
    b"AP67h4YOswL6IHKYJMirQItuxz5EH/EWZiUQmSzx0HdczJGrZ45n7QKnQpanOn8P7HOsve6tey0Z6rJMPqSyXpqF7StOlb7B+W7P0C2SuNQv1csQ"
    b"q352DQsz9CupJSWveeDscByKj/GE5Z2WG6ak+7Gzwv50b2xMaekh7rXXl0zDqlvGsF5lVhVPYuW5bpxNZ+dbe7Yyam09U1bWR5QbaSNfriiiodmC"
    b"zkagcHZ6HG3mjnrd9cXzErcjb+JWt4tk2z8NsTzhgcB67shqhEAWjuFrj/b18pEHLyX9+3/hGlQSf0BVbljFPUoZDjqva6X053UaISEOdY+3I1cT"
    b"Vlg+jiTkIyO/cjVz1WJJ27xrWLJQeXU6FkaGe7HFdJLYm/BUwyrqXcl5FpLG0ZN/CtQV51L+oM4qYTv04JkD8n5bIW7rKUpug8hdbvjDPRAPM9oq"
    b"SR8cZlIZfpYLOC2qtEhOIlyMkTstt/TaRnMyn51FD0nnNtYEBQMO6zzJbK0Yw2jNaUwo68ZAx+AKi3y5MQfcCF3jsGHq+bhS3NOBRO/GAaBa7BnJ"
    b"ZGp8nclFGkzT73IkfCnUSRo0rhFIkWPoG30jwIz8ovRsQfYoRv3+8WJw/mYnNvt/k3Ueuw2iYRR9IBb0tqSa3vvO9N7BwNMP2YxGGq9iy0ko33/v"
    b"OREmhn/Nn/Q7oLnRb98dDRm+L10WCUmNPHVNHrfICqhn2jB8PFGAa0FTYbBTBXVnXo9bNtFbbHD4ZXnHwouaw58WWXRD11VZQW438CgfhnDbIwF3"
    b"ebWLwkFXA8hEN4HOtkKAgHxCpLckKfO8PNZVVY/H6edlOunvov4F6KgEYl44Dd674HBOfvOqeldRm28H35SluuDGjo+ud5guxNXmFTm73VevGqtg"
    b"U5kfek78DJOVdFQyTRi2qc7nI/paxcXT+OZ1bfIOCQn9c1VPgkuBVdBcno7hfuPP6XHFN8WXKyMcKja+vu7FMYhnlTtV2YqvwCrfawCe/spNgeu+"
    b"Z0SeXNdvWVwxxLAbRIgHkmS262Jo6uHUs6Qu01Cn1GVuDYVZZVnBHN4wxLZZG0MVPrIss1yd6aEedSTXnqvtw6oscERcSeLlRfWvVoaPp1h+5ohI"
    b"F6UAafTggHYRM8nrNbHd7NaqAbxu1+DFWKcD8razJGTeYRIw+COHIzD1xffxTm2ePtIfwwsCPxAcoXYdmREUElRF9LtvO57c0wafj/4IV/A+BEe2"
    b"O9dmmfdUNfr78kb/AgVf/h7y38cAu4pjPr/lWP59TOp/PiZcZb//PDP//5nij3V3YXSXTaK9GuknsY8TIteV3A3NuKjB+J3Iq5U/p5gZbtNfIgfw"
    b"GBKMpEWL0YmB4EqLx3LMM7nBfRg4rHkOZcylaHQTRTBjhdbgNwnp7ix3nM0wutVUeTZIR0nMI3iLI7BfHhj8mtefrCKGQAb4Ch78DbguoH77k60T"
    b"fI91ZSuHnvVCcxdy/YP0tp7pAIW8z6zc/FNkI133YrkDw9XKCg9vv7kvHneidCLhAqHTqze4U3v6SPZYZVLZYUGkCdTHkMA4vOcJIjg3+Z5noC3w"
    b"q2CqGXpmGy39gscBfC+b7TQ+302q3ticybG/bZl1sHohnsWyWP5dYm2JdTXpjFKBF0w7eN4aR3Hu7LC8PV72/EcGD2gR/cUeNddROkZongJQJUf2"
    b"Ldn3p+7dFrFNfj+trX2McdhDyPofaqGGWnsLrOLx2t1z8DnMACxSEgYElWoMEYcbda383qlu00JCX3QqVzphKqDFGxQFk2/FqBABpnsT3ZUF/cOx"
    b"9hZqSsNVk8pVnVrZ75yz9tQpdzYqEI2j9NAEDVtkDa03EMfipsOPM9LILgkbwpns6aD++vxRurKOw2NVvZo8DyxS047LR+FDajH8SDW1V1glndHS"
    b"iitzA7AfFdGcgE+mgS8zILh0iGhxRlUiL+TS1dBwz4CZNxe0Q8dtE/GMEQ1vryaZMMXeZ0XIg03voikzSzqnx/xX23tAoNKLtbkwh0YkDGnIQQWO"
    b"BACXjH3L+pmGgYaYc2uBgCt37smLji5tiRDHiVJ1nPvNNGjL5fo9rPbOh2adrLbFfLE2QxNy6a12amPBx0w/rVzJG5/35dVVdCV8Pgymvt01w++C"
    b"mBylF52+JNu7cn/gFnJKwtQ8xLCGzW4CxDrSV1aaUdHlryw28EtmJGfEexOxlKN9YUUZVxkJSA5WMKtXkJ3zqv32YsSLnTP5dqTxdb9N5HWlr7Ad"
    b"k8Y0k9/fLPz0FTUniDrXQhwXB/3wdYr+XUUQBq2Dvq0Jcgu2KT/nzVrOZcAPKwh1+DlQu/OtL3w7zNlgR+3/3Mz+XQrHCnZsqF6Jp07Da5ZnYM8S"
    b"r8Wxx8FvPaiNruySE6ovaw1cgm8yJBbMmE8uDHHLCblI/3IMac7efkRtKuC9s9jNlQ3jAWQIHCDW2XPe/HdJ/l7lmCNkE6QtY0TyGtoEPXoI6kWY"
    b"JX+YFYr8Ljh9MpNnkyKZ29N7fm00vkuSd8FJ5tXVALWq0Zzrh5+8V8VVEWQ5usc9sFKg5Rwt/DlGQnUMQKBFgBLPWZsNvLTaL97x9GU5vP3QWtBt"
    b"JXWSoVei0TWdQAzQQQTMmDmAK3eT6Dg8Ba6P/mMaT1gBZXnwEBGd+IyAKBomZA/0xO9mx/3+Qpm5k2i6hAthOirRgTDg3eAslyKYju9hoU/gLukG"
    b"Au+o1hymBgtqnObDxOKJqn+4GQoIuiUiFdj6sQI4bvDQDh6rl0q9s21+hHgU5PMOitP9jcXkAWttt2vHL03Q0IpoSqLDPoBgZ0RHxT2KBcotchZG"
    b"19uFsBGH2d0xbrkMCydHXM+8R8ET3pizmeioBhSryvM+3+M1H587YB2+xi9khI8u0fE381MClmZ0ymECij0f2awoGCOMq1QSpzOyM9rU4g3raGTu"
    b"dSt0tzyXVJkCDESw8p6oGdCfuI6wrzz6cK7fNW2BiUPZ5JiBYnce7eJ9YFSOnFw9gk6p06JOvzVayYaMRi9wfMFIokTjfQaI6aupX/o+ytJj4N/2"
    b"TgPuc6G3r1gGhmUDi+6Z1lNBGYv7+DTZjJFPn0kcXzDIDDug2rtPFvuH+RpDgLeCbkGixvYgM+2zpjc3qPYaDIZCJLL5ZMb3pYMKSfKYx72RLAOa"
    b"TVw6vUh4iA+jsUnQJ1E8vzWfzF60Rp5WDAqGT+zbNwL5SvClpESdk2x8re6Wen5Y7Al5tGV+otgkw/a5PXVHJDSaDImNIrlnA6LIgxatWOwthNl9"
    b"OyZjM5MdKYi0+OJ76gHi9GcELtDHPjuN0NaDW5ZENVNT1trNpXwOdmf/Wcn985Ou7WdhTFloTBUzG+1gTV15V/0M8wyWIdVYxfKNN20Ac9Rc5PbS"
    b"sNBHSZtzYtpPk8YOt5EYNEv1NlYMb01RPbfzlsYLHEYpIKwz98dnh3mNeesnFe5XYgJC0l0A3Yx+aplWoajQMnQVyfytVR1FXQvhNez21xRfrLmx"
    b"u8YUruuE4ZVUhiua5qgGA+WAz9OhyCFOiu7EYdV5w2+HD9w4N/cT33Bf7R+7JZK4idwXk1Ej0W0ka3g0kTlKXz7HM80mnWeK2az1bzxfxxRXQsjl"
    b"waj5+hB34bLPW8SFRtMJER5Z5Tc/UsXCM1CHTDfjIIMnedKMAtXhELcX+DpyBh3ayCS637sz9Tbp717ZvVof8G/vXfGJ4ztKfqksFNyBAEKLrpaI"
    b"U9ieqVriy3q/HGCun4X7AC6NuxWs277lYzrTuN6G2OOkHv0iyzsw1xrYf5eJeR/08GQKoMDqpPCMJm327hc/OWnND8PU3VpST7UEQApShwaNyBZX"
    b"N7/p9/jkBoiXIOiWRaHPpQdGqP+DaC8zHq19V4KZQ3gdFiev4V7unBlQ5c1OtKQEfa3RQzBoAtei1rIVO8hoe4FQW2dQAdSzH9URGMAjv8tbonN4"
    b"QRM2GFjqMgYRZD4AVzA6VUzSXAIfiBcrmSeEPj1UXCFgD54DOCn9oETeuTypSq4eEwAtdlJ5JhzdWj9rSfE++XAL1vIDRr52TfWw8Am/arTk6sTi"
    b"h2QIMfC8UCo7v+gMkhRR0CAlFylCgtRFge/zr/mA5L6DAJPKaN6MAKtfFggUKEi2LbbimyWVZLGmORJFYNc2Firx+680youAwM1MJRQ3kJHGnyQD"
    b"UwYIKKo4v1dIkAVioWiC7mQJwlQ5eXQIHtZriPuVAmAvj/sWyqqA0IvCsLZnceX4jZaPZ3wSwC9terj5LUfeadtTp2wkFMo3W6sgG1BE9zO0D3qU"
    b"27C06dhOJWqTXbVo52VINAZaJcc/oJFqVMwtqIWgsRgttqmvRFYEFb1SK6QVrYlpIMOIABhrIT5vpqAi4nr/vhC7nzR1OisETDyuTVm9MR9JI1CK"
    b"MGGLV35qedRon8aCOLZbGRjB7WgMAFL+7Y+VkI6u6gdp4nag1ClbIFUytL0i4Us2G5ypTYP4h85R9Fx6kn6CWcHbDxd/XUOGDtDNL8+gkhqNC+i7"
    b"8lX/gW5t0jdYQX/WAZ6RdMHYwVsNst5FeeLjFiqJ2Q/TE02U1GdTOafB2nlkDWYCZeOS4Q3alkhW2OQhAMnBrk/LcM2z1AYYgzfJryPrxORQKWtS"
    b"8zqCy/+SHHA4agd+5j4Dtu4o4tcgtp/ySYXZv+5ipeOJpytVnsglH/ChMcNokdWfzJ+wFWdAy14jzUeAKxUX8nZsrchIVz0/AQCPsf2m6XHd2Dlz"
    b"VCZRSC4/xBekPxRPlzJ8tgsf5CDIkV/eRc88vBvosxWmctPRLolgmcCgI/+APbLEYL1eHJ8+U5lj41QQ0FYXS1bewaE5cpXhWjdwR+oYOPvKScmz"
    b"O2D4ELIthcNbb6JiGzmRZgyAcgvFn9vheqT9ci0TUm+4+8eD3zW19GpiNBTmdcC45QVNzPwT9WWt30WfsA6NFc04Umr//BzDhk7pR51SEFLFcrY/"
    b"Iz/ec98n8TcIwJmvLAjcu0YJ6hl1lwL2JoMFAB/DiMRpy2VGG/jbDggJrdcCFYW59+S6w2F4mT+rQgOIouX7FwiaVde5qI+bVGB6LTjScec/Jf4y"
    b"EWvmW4z5HkNvGj9kx3l45taRfSqSjFk+xhiebf4m9kU/uDHAPzua1Bemwqv1mJDRf+SPtJ/YoseOrBZuYwsYOxG+42Mu+/UdlW/3ioTJF+2Q1HOW"
    b"s5kq/+Q60aAl8Pus2yy9L+DJUrF7s0RR/ljhXRQFnRwskEPPLG87u34XaFNP6CG8ZMA/oBjWalApTC0UjEHG1XYvT98RBy+7FO2rmu8JlLe3hWjU"
    b"zL5zuvIKj1NrKks3WD3s8qR9SmFEE/9SDmddBSKKhsiUe8ttXjzvpX7OBaTxWi5xLfhwFrYVJBgD3F/30yvcZ52K8cSjDFvLoZpC+2m5gsvE16iT"
    b"Ia9+6FVzyPBBT5oJ9+eIUP4jiA9p6PxcHW0b83SWLO0satO8ho370T9SqMsf7fOjOF+l3t+mNzUyVvTcuza8dL9iEI1W/8LxsGhz1gORJ6HnOX/H"
    b"E+G+9+Hm7j12X9/jmrD4JscSAFPgRFL+GADC+3z7o/oNAz/cXWTBOvLN6V67yooXXAvt7YiQ/gz41BHBh0lJZE3XEuoLf++FxJp6Lh8y4NsQMusW"
    b"QJ7i+egmRHxD08EyoBJXX0yyrKZp+byLOafKGQjXxe4rQSZWQ/swRwOFIs+mGpMtJ+Sky0xGBYKQqhf6yXYNdKloIbQya2n5dFGCVjsYCV4Omm12"
    b"pvwv3rJ5mpabgYIPjajN8mVTYXvrPbzJ1IomcT3iGP8COzrT6zPSQS4Dbn4r3C2m53gMnC0YJ3/z5vfNavKQRVHeFqOzGrF24HETOIVvECWVzNAR"
    b"W+enmuf2svVHGqScXz+ud7jIKprl3kbNER3O9Hsr3v2ZD7f4aQtevlalJJu7OQvOt0T8SPDb5DgldlsBgcdt6eo5+ALSS4ZhaQNAQKL3yIoVRTjS"
    b"7cc5H93wiAZFEMTvpLc3hScXvdI5SdvS0tCEOfo7MPzvgwikv7He3Oaed0hfHNw9U8AU8VZaF63tfe5nclspA1Po7DJxEaDV32/5RHFS1+iN2XXf"
    b"JGy4MgEEDD0BV2BYQ4a1O9FDiBHKtCKEjt3IjqawGJDttpaW0Ufxggkb16mmLb10cxnMn7eKnOmjdeQlpQ85tp4uUIkDxbVl6yljwq1WMCIDvkH/"
    b"e7SiaD47EVSiivvgC67Q7S+RPFOjx/Um9k3v8FQAchv7HrWmL1OzFpVzIdzm4jV9YL8C3McLGMmEXkUlTrLgu9SVdBPmCRU0hAz4hJ1CM8BMbJrC"
    b"Jn4IhDw3eE6bxmC5NgTpQ20mPrtk6cfmA65sKYgr5UP9fM3lstYgIH6It3WOAtuulmrbc32/fnfS3124P4jEjipvIPXBiQmKULCzALS3w/qgg/4F"
    b"4MSeLGdQFcBKX0e3B92JMQePOMjtkNnQFNmEBAYvyABZRx/BufsvWQAM8lPsVH4SsZc655JgoQvEtaAzuE3pHi5/vyfwUkN/ruxnwPzSMjEA6Wxc"
    b"LA6Ab+knFZO2qz/goVFdK5oFpYEde0qfZS518cvjUEiTdGpbXc+W1zoIQ1AGOj1ZLInWMp5JDJyjgxISC/q9V4PMqBo0OmcMeKBMf959UpKMmPQ2"
    b"TYPuc7XC8WKRdbOHs16SBduFfeCDvyyDb5wSJVTEkSNq5Z7uGgdjH3uqDKFC8XFuPbXUnt2G5qQa7aDvuwiyhSmgOqC/GEDGHmfveZYNMdesDDOd"
    b"Wrg4X/LU8g5330E5Pmu47BWdgWMuNJtH69iV19tRLmxGsxPZqaNs589xdcSozRaUMCeu0U+lK4zsOJU54BISSZXHH2VCTO8aSbHSTxG762KMG/TT"
    b"fO4t4sDlqhHEtjKnzEJNTQCTQ3ZURb5GISSE1EK/yOm+2aFfF0ndXyLJcfXvmh6FgsMMp9ulk30WCRFMEHJJ/mqESWYhVcd3KmZzFnLSqn4w2Dwu"
    b"t/YWqy83CKTLVtUvMqw1W9PXFqVzzeGTSoeK3CFOEbKzvp2MN+H59uTb4240PpP20DgBdvpaQlrQ9ZizLUVg0oCmSSXwn8YjoHAhQRSNxM7aKfUY"
    b"7CKzCsDAz6srBhAQRTPUWMCOy49d08rPZGF4zG6dZlTNUg77kQT51ISnoOLLm05ReAMwRkoMLa9EItoi1LgzStnksy8t14uLFjvkrXnX409PgLm5"
    b"fzV29/k+fcVavOT60+E0l0BVzS+vf7V5uoOfR9Hsj8JSuOxxmkWJe9sPKcb1Y4QJkayLxtwz8bvuWW7Msz0+uhFFfkfkV+yNxpKmMv455cn3qPCz"
    b"f0hMu+OYC5H1W67HOPV33FfSci4paMHzxtI6nOo5FpaOv1ENFsRMqT0/FDYNdCju/nrr1X+McFzXaxhyFTmUE+0xczmZ+TXkqV9HgUW9BYRhCEYr"
    b"+vt7GpcmV3nsA+X69fXDHVl991IEONzkHlT5s3/o41UPTURcuTHe4NqjpSF1qVztBjRsqIpwN7wGwFAGEMKe1HefqGMxRIeub6mSFbJ8ffgz/soU"
    b"fNPFCP1Bh6qHot6lrRskt30cl4nuPmraLaioPnhlbih/Zq/Bo7uPuhG3t4bDOQyq1Wek0ZCoAC7jCcL+AXTZ2BaO7aq/uHZzxoUFgtQsisDxS3K2"
    b"iyiVroX7yW6M5jzD6c87FGR3b01KrXL7V3dIUWnxaKgu7VlJJRPdRtbmGz6l8iM0WdrzuptYBZss3lbUEsFFrfCpjPxVdpGwXplWAY2gucxYxZVn"
    b"sxAZsmHR7ckU9jD23IBDmHPy1rXhNv8T8/ZEVzY2S3/PkkiZyCzAoeaeS7eyaY9smwDX7Q4fePoQCCt+s/MnuV/NVwjrmH/zbG5xQbzYBM7lxvXf"
    b"OubE3c6Gq7ZZirkyH4aI1RBrMR9KenW/q1WWaXREZfklyLUstzG/MUkiLhfZ14iQg+9pgiksvDvdGpLzHnYT+H6y2xqIY6UZVsWu0rMyQ9Pz134z"
    b"o9CRYHnzyTp1PDKtYsUf9nE/l0si3gMQupHC37uMe3Pq5dmB08c1BpAfkKyQdXpP0RgRVG7lpg2HBHikVhZK4xG6yw2cHxuTekYLjrUx0w+1ULSZ"
    b"OEmWlSEVtKOtdjz4QzRL7krTT9nHIGogCnqaeiQIOiT5QvbzXIR3r6JmKWJG1MlNOOJBYMqdScb1aan62saidOAut4DfizBFG7i3GLS/z6R5yms8"
    b"8JynOxn2tuasIzLoVxnO1jyrSMnA44Esj4Egl6TsrIjGlYGiCrm7D5+xoPxufiSqPtwV8GMRTYEV/PjmTHjVPwTBS7Dh7Hur9xZ8qyFtIwQHKR6y"
    b"1dcoMJBKPyTU9HBSwIEYg5vwa2noOFX4xDy/K76xhYQcndulHaRfcMttZNT2ziJLgQBZZBb1bxHFJVhfUJoa4nHCnzyhpayHoWOlBnBE+FGVgE2B"
    b"J+HmhfwsQYRZ2vHthQsMMmC3CrQk1zz6FbrpSWm0kV6uudb+xnT8ueINAFxFwm4bc9wESjkYkn8usmFVZeKI33s0bH0w8BAmCvmanHptcvxmxihA"
    b"0NQ2vHKP4utEzAeIiAqnb5P3HQrguy8u4Yj3ZgQkCsOghe6DN47rNUmw3bBbkMedWWOWGtKNwLMx6zHcQao7XMYIQ13vX6go4ixDQQSIGdw47Hev"
    b"w8ZNmUst+AEIeOh0CZJLkBndW8xckAL7YfehSkX21/ULQAA0sgNvUJR7cwLDfL5fIfa+/TQMch/rwEDESVFwMfMaoQX8ciK9CjTlXd3fqg1NVUDq"
    b"nty9G6EXDi+t54oTlEA2bV48l/1CRpa/yrhYZJuX8K0OORlzfvtJowWLoGrfRuOAkFC58tNTY3raVn+OxttqIaK/xyik8wJSWQbP6C3rxCVbOAij"
    b"gNKKbdN6g5O8ZfAaHbZSqldqyic9X5WbhHRKPtpuVSfc/N0C8RwDwCUv763bDT2RWs93hWwYIMkhOmUInc+KBF34ZDEcmYH7tim/B008cb+K0+E1"
    b"44VMKwQwG+U+zzf1/m4aeak97G6+11/YPdKZhwMxfQfMu9HJcGVuQF4p1uM5aVRqST6m9PKywkreIWv5TWiSJVKhTwS/9MdABCeHhDyOOmnWLUzF"
    b"5o3KpN4O/fGNj/ChsNTwp5cnYfUbEsitVT7CXVj7g90XW0QEOKffnAJaDKME7nwEQh+yFz4zDzPRugOhci8poXeADjHe7kMwQHNepnamSfisQHBj"
    b"XmjA2q+SLYYBwKIkyIEEwFLOfuVBdODB1npAwmEX4SCLZ8UNBRC/xzNhqKr8g0zfKLj2yBcPlbB1uiBIa5+fHPRPqkbEw8xDJE1pz1mHo3udXwrQ"
    b"OMTvj1vVEpyXzCKjftFUgQC8D5oBnkukkTLTD+/QziI4hp/YECn4Xcpw6nBdY7jpWl38iN7wnbAAwIracjQ9PWAuWT09NoqPpdDzMepYPw95ni1M"
    b"yj4am9d39Sf0c714EiUNfaZnTZHK8mMRk8VvN715F6wgiqh/mItBWYQqWGGzGTRVxt9l+MNe1lKw7jTeOqnLQwdJwHmGITvSAAw4HLvOkHu7bqFf"
    b"74cFqrsTW0M4F6FKXZZ4P7nxRt9xmNtGBu5hDLGoGSdWsvmSZa+PtL8jlsavAAyvgIFAC7Yu5EuudP/yn3aGcBPuGREW/KnB1oFSJIyhOHRcZVOf"
    b"7NjfG2vQmNOXKIP7g+0MM/K4Ku5u3Y423qhQxTfMCl7flh0ghdFfHtjBubaNqS8XpOgAf3EtRY8Kj3w7F3LzfC0sl6106Lof7F1k93P0LyWf+cGe"
    b"3MruBr/1xn6nMjOZMct14FxzecrrUn51yKMrvzk8iQ/3Uv0Jmr0wEJ3WEYKC7p8iFNDPkotkfet7XSRZh6RYM/wikREKoZtNtEoB2K8/l7HcDRoK"
    b"ZwPpYmtxGgtdflOEESSgV2KlExUs9M4eY/0yQverMT+jYVJX3Yps8e+MF93HS4prWFgjH/fM9ADbqItW/fAlKkyv130xXZkv7+pgfeWUFi7quJXo"
    b"TNiYM/o1dIyPQnRocfIbah2Vm2UtuBx4m+AU4iot+5urfkZ3nRXa1IAeYq0xpcd4t002ULNXLkW7e1/SvDayvx9N+vLCcGtvSjoq+hm/d7BJ0F2L"
    b"3PizJ1ylPwPpBzyVa/VWKD2VAYMxLvyAaVzfj22NIhZQfN6lVhu/vDOy7VFI4dGb+JulYqNLHim3aN3cRqEKXGTFj4tXmGuQQ5Kju6Y00d0Oz5w7"
    b"rWA+acGnyva5ptQRstMIBUEZ9yWZFavyljVAOJPAP46S2ukw8L/IhI+Ij5Tt2DFY5KBEarBfuX6f1ssyvz8/pzZEg9EgPTtkjUNsojyKfCkKFHXy"
    b"BVkrruABaos2G44nvvSTWfrn1dHxpfFq5zRQovwjFSQbgy5t2MHzkzjZ0PkhyJuqtSxZS80yPSCquhUeNUntnkmS0ZE+8BUwRe9hciPaCqAbmVrp"
    b"15ZXSGh+AzKcOyzWbAwMNQs8351zc4Yvlnsz3p1TXeW1E0QZN8m44si7KxKhI8I/61wbaBDHvDmLXDuWfqGF4ENm9siSZGErDH5lfSN8CqveR2ve"
    b"bGU+cFHIMzJzhieTwzyZ3Yvj+W3W+bJVGH5sp0qV6nNV6SNnZTONvlQp4TM5LEGDt1F5gEKA7dVMs32qM9zjkQtParIMl0iZMjHoKrsNoCfhYXBH"
    b"V1N0jsweZEFbFNtlcZN8PrFlYNRLdoL8427pFHg7t/pIfc5yHuQktPjL31/O1cnZh/CBNZMwaRNlHX0opEDkQ0k3JU4wr9rIMNOkHYsHePr80brr"
    b"0C2XFbWzNEofqr+/o/cMmQ5Q35wEoKP9Ed80LGClSZIrQr7d+ZxOMzOYWXRC+AE8HRt1NS1k6d2l5otXCpCGyoflvpz3ORa9ABaIDK+w2c2kbbU7"
    b"80anOd8xum/YEOaiCNmP0RaMgy0PuQMDaqzRcH0KZCxMhsgyTSeyyOECEf/ZuA2Oy9R/FIHwnPSj1K8d7W/cLI7/+jd5D2aHEAcxUDnPfEdMle5E"
    b"UvoyVEkzVjkbwpTfispWCa3J+hE2yz40H5tnC1ClNICXmE/ziIGbS5UI0DNht3krYYnpfaxVa9griUymEzb90ltrhzrcRXdF9eW/3S2Wsq1Oatn3"
    b"c53V7dBqjkywl8iRxtUCvCBaLhR7osTDSRiHZazDDNzbabS/1G/zm7Vdp/6bYNgByBmpYJqY4cG5E/Fm6uW+vbrRoFR0JwGFLkD5nml/r0BghFPS"
    b"ygVQN7tAI4oFFSC4bEYxG/YYPsokcVc2P2AUQBgxlDC5EmyHmpndRR1f0sdO6Oes0xU0kOK5YQc0gdeoGL6vm5cHCHBQN8DrycbB0wzGzBfUVdpL"
    b"+iDmEP08SRL4wCF/cTo7H1brKv0ASVCx1uxIFezKD0ZN4oANRED/uK2bVvsvdNC0RvbflrLpmG+Sx7tvSbxjzxeF1TO6uZX91r9hYIwz8Ay5kkK9"
    b"m0b1wf4+DJ5HHEQtTPjB+/Le0Xqg1iQ+kgWyFtAEyeG0AFSZe3zp0Q0fljzZGpcE6fwDM287rDZJgkexJ/YKgZq3gIAZPA40H2390pxsW73pjTj8"
    b"laGPpWTl+VEXhzGSfBPUlIeTyQbykFx/tMBWftFaBK3fU4LxGBIWXwbZmZS7ojTH1O0epE9kk0HIDORtC6ZY1svCu1qegXzHfsYKsBQ+dkMb2zX/"
    b"AMs2BKMxnsL9Q77hjGHPrDih+E0ZcS6Azh2OiBEGmxkvPzuwt71HuECh9VRVQGYcwDg6bSXotiB2Qe100JrYybL/blAUHM7jsZNO4dcLDIDJizpR"
    b"1dGYK8MnAb43PAPuYnAJfwqpS/UkZzXaYT4zcZukfBKUIi3bMxFKCsvMPOFnCIxc35YnGiUpkhPFThqixoFluI0HMRZjddFSHnU49wTvOY/irCZe"
    b"kU462H1HhaPN4qgxENywsHFTSRZpe9y66L6TkrnVyQg+wtLtPKdf/bf1wzWc7LUHAuoxkmkdSq09Sm9PfWS8Rz8+jz6WYDYxeNpYlDru2/1sP34P"
    b"2+5Vx/AvaYjE6639Guy5wN2smWpZTTrmoSptwvWl6utGBp96LrW78TYFTyctDLunW1RV/w784nBNm1mHsKwqDuND1T7n+cW07xt01BFnMmwkESmi"
    b"vM6ST8W2DMJ+e5G21LnOXrpoWo4ZF8iUQXEa8m9uX4aNOlV35Q7mCfA3m5GT2E5oDOi33BLVqxtT2/MmoeWve2G0Vn0S8xFFP4RK6O03UAHb8HMT"
    b"g3gVhec2WchtYNKcbp/NPfuEWUkkOkeaGJyTXbdF3NQVxjEpo0dGRDRifEt33zcZ1qWwflAkTw7ArbbEz6sNcZkuzHtb0hcKD78J3Rk++RIirbgT"
    b"tr4rw6Ra+5N8IuI61JbrxwM3/M7zRqMJFXduKnxY50uxYXfs0kPkVq1dX/XilxhiuPFWez3pBS9qGMibe9Hj5gStHGtQ/UUmWVeuP8FkL62O3ea9"
    b"MOc91LNtO3EsipSxiL/v8gKXFFJr/6sJOvmBOIQEYX4t6G9WvEJragwmmLm0DBP5+CH/oyICzKUBpjAHNCddpPUn2T945dzs+JOTt4Jm8ddidPCy"
    b"4s194UVrGQ0tAe5MUBKHkQ9AvbPtU07cbEGvhRF8e41xnTKZZ3dZrv0bADqaj0n8zn1+EMkcB+HdYH3oEhABbLq/egEl1JbWPPm5s5LjL7Qx4CcB"
    b"iR0AQFIwUtNBhdInsJFw1S94F39WGnCPrsVEYvIOzIk37SFj4HtwFoPnMNU13nj4PsOl4ElLL3DhMir0CLv+G9KzoWtbbK5rEDrDyqxic8Vnt5+Y"
    b"gJj9LGFcyUxFw7BOQmp38q4iV4CAfYGDW7AB4hhBVBGM6zdURGuivWcfHBBv+Cd7qRkolINmimVpJv7VzZ7iPQlxxqQGZKz1bsjCcFSr6LSiwqmq"
    b"b4+zh+3hsl9xfno4dnFQkcKeGadHPmpAmGmqraiu/yVLJYlTUZQV0PqyFrwU4fgREz4GAPVyfdARt9YHL/HVjNsfGwazn9IcSRRARiosmr1O9W6x"
    b"vsRBoM4JX2k+z6aboGSjNlUMzZGVlxvJPJ9Lujv3K5/qtx1tP8mOz09Q/rpitxb1aA6WT79ebJdsQ5q8kOBUNmrnZxWB145xyp2x5+R2XLzaps80"
    b"Ran9gH1YADsIPx7wmpGXVnLP4RpUVUyYJ7LoT2K1bJSr3ibGC4LXj0KBGawOfWloXIKjcGuwtzzKupO3924uIcDM91Q5RnmW1Tdc0RMRejYB73QJ"
    b"ELyATEbjQZ8sKbXmDLhtTy0/yHtinyKg+ay8zSmFMXkpRyT87kWYjOEar/IS2XiAVFtDwAnyFRz3CW0chIY8WBXMU/xRfWVk0PhvjsV1UbJyNmk5"
    b"HZV+y+e0A4KW5e1bP2pUaTyDDZWNMdMLeleAMxzPjZoEYcjJZ4Ys5CCl6x5lu9xeQBe/jsNJXaarK+IrIIN3V2w9s9FUBpXFzEwA8bprsbatqYkW"
    b"mnj9EiPN4+85hsDJ+lhE5MMTxZbztP53zW00E5dJI6uGZH9eIWjPJHV3v1QWPmN711Bhf/HN/mx06utb5GKH8fiq80OLOxh5YFmV6vLFIMKb9ZR+"
    b"SUjIB63vquvdVMAdr4kHWPyBUA0E+Tk7GD77eLEYPeCZffDZ5u2fPqwFSLDnwiCF9fVXeizQc7UQ46ywn8N8f+3+fThmhsdDyBTrDhL7poqDSzQa"
    b"wIzlEITLkUfCmFZF/ADwvU67JofdyGCxbvbFEzMDMtpkec1VTVuGgR+WUSwpkDF7IQYHnrTVJRZ+0bjsb4/C/POaHA5+OvsbHKlPhMcGC/Dscnf3"
    b"K94c34kl6tsZFxlr4sLs81TRrlltypSMV2ClVFcfSie3SlJir8GCmnH9WzLuqZ201Gtj46l+3w/z6aiRtUPHzXhOEVU7yXbe0n6ywg5ugJGc+CvY"
    b"xSlprCQqx0wujQeKUgIhoUwDjasbchcqznZ684cr4NE5VZHcvAt7euRMXRXYjHJ/RA2+uEayK1YXvKlISJPm2kks4lgxP2wTcBlC4/cGoHRtnuVh"
    b"gyCjZ6rnG+GDyCr8lIY5YNhSfD8xsv6gizjbunC5CWfmCBze9e2XnyASA9D8eoe5+jcOZc2Vn+Rh3fXT2yanvpKl4m6p+M8v4x7ATgDnV5adApzf"
    b"3vHMHkhYhxz63F2eZvNx2F+Ctdfm9P75paCAj+jSA51cKR09eYx1M8Jx3KfWmdR4ylEHZRIeUgLQj1P3AR50JdIc4jA7FcdZu+tU6kVyxFTYThYP"
    b"30JXWGLUrQTr+58sx3fa7ApCo4pH1WnXf2/grrD1KtTmtyytDQcuBFd5GKSkq392wiQPQtxE9nvf96AHKY/VMs9XiHSkAIfv+5Mea4yA6ffa9wHJ"
    b"0txMDz7/JHBFax9O4iZ6xqAQ5f7+Icw7jPHPIayRRm+LT+lPpKwVN4wX9TCv884tOGsWHda/1A4uLpTIOr8JTJ38Ltn8sQETUn+PWUC56Ukq39rM"
    b"7MmrZWI3LHFsKs/QXp4+jU1xhEnNgdVA8uDrdvx6C52NGfE5K+2j+ZcyZNMCK7Xgfhrd4B/blC5adby5CJQZA0bRiQsX2oAowJeAvdQoA3xfZfvg"
    b"MzOFswS33yRZPcHB31/XsJpMo5PJ9xEVbnybCWgT7xIK6szXLeqCDbE+yL0DIhxXRPiLws6Gnh/+MdMmk5Wp+rCk0sBtnl+RO9D+d3ltl1jMmDgt"
    b"nxzbErQeGpfzRr7PzVHgYx9v/3YTPZC/Rl6dQl380hFFPVyIh3oLpfm3K4Mamo1Yq9wAg6fGogehMACxF30m+ZHjdk0TSM44ORQjmSp62mkld+Dd"
    b"y97O6bPx4z5mRFJBZ2IEqKs4UX+4oaCWx8lNJ523S7nJOI/oNq2uURaffZNBkD0TdsKx9oDLQkUGMqjYUFHsQBdgEDzDXxCwOsukUmu3S+8gy3d3"
    b"rICwsZBj+KZQpmKoU3yaEilv/dEByy1A4q2yn3S2lrdNFB4srw6zNZfxu6xT4/XK0npLPyyCLsxVA9/+mHQVu1pl0W35xHnF6oXemCW2a11zUxmI"
    b"aq4pZld796l9Mz8cXhLrMsNomR9jM2ekaLi3DAVi7A1dC2nkaARBKBQrc/1y6/npYkDdSB69JOJ6OfqLi98pQTLjkYCFGaROr4H5nXPck0y6dYqo"
    b"d7Zl/wnhb1yA7LpTaPIn7xCTg0rtKcBtVJz05ZDF+DYraQ4Bqf+NForWxqd1f4acGoMJ6U6l8eQw2T0puqbStazPn+3iz05EtM9ib8/ypWcQNtBD"
    b"1KDxq0MD/svruH0QYJFyy1fny2JkozrgpJ+/CUnnxRdzN0CymyqPP0jhMpMRdk3X9XYsEedYDM7mffkT6dP0xvujLVynV4VgYw4aq0pGk/XvAn+P"
    b"/NLFX8pgagflQc6Cfl/A1RYVgp/3P5FsPZWPYbXCfKeAk+gLiHAkkzbXlz5rcG6nEWloNPtFJ3CM67xxsA2sS6+IiLp4ZQ5fLVP4zuhq5e8WWTPn"
    b"BbXFB19BxkQhkWoAqKZQsm+J1dXazrEDsCom4jGeBUvElkMNUFfm1894VZkDyDEED8wfztLUtwHaDmLmQ7sOxxsU9x66pvDjvitdOTm+QNNG+ZI8"
    b"DjnfJVc6pypkkDsVH32R659eH3bTw1qkDGhvHP6kIuBv7bjX2SIbW41+Thi348TuMO7zUON3ZeM1/sWU9yC4TlkQr+G2OtCDDFf3Mrdt7+AEJZv9"
    b"6i+27x1feQtCRpenHZ0k2wAlov2LtITPWOJACqpVDGJ/uQhWr3D/7fLtYxvJ82V+vhhazPJ5DfQzDePwmpIP6vosY243ca0M9b4qzLc8L3Lls+Z0"
    b"EYnxfSmv3D+G4U/N7bkLQCi/8y1Uvbfkk8J+hRlbQP8rV7Q42IVK2U94komyivWuGI4fU26D7x9EoWPg7xMgm8z68cVzgwxtg+VFys1rFNEPYTC/"
    b"sbx7kv7hzryVFgNlq/Xj8HSkTZU+CXUsV8aJK7D77OwKxxVpE5mDz/HpJOW52sfnx0c9uH6X7DHRjSzKvRiqB+4Ng9UgOShuJp9tUzNFZos5+2IT"
    b"a84U23LxHTGKCc3Kb5/AL0eE/jz3I9BKY8Pn/FJVjMUt3C9oPIDM05gpAn5clow5Bgdvd2/Ox2+S+obnmaMb7ZMHmZbQV/Mr03jSWXvnkAWaIwJx"
    b"hoLShT6UGVxyEnYrPRfiuGWb7ZPlusEshC/cWcuw2D4nwd2+WS939U63XfoNvKY6Dz6g1MYrfzBbW/L7Y+m7/bEojHmxss8T0iDCexqCjQ9XQ/U3"
    b"8KCWjSIsLCSTLzAAYyKBNNnhlKk4A3ywkCiah3q1ed/f30wr3arB5LSUdMTwod8rhSMWtwrVGHIBaNu9a0ykZwTEyePpWZecM1yUozeFs8j+tG4S"
    b"np6eFANwf5f5EMU6pg/+8cVqDg4t0WPTCli242BVjOo2xgnRtnjctsHnGaG6Gsqm5/ozKPPZnWlW9LWUCWpZ+rE4uTQKhhg9rip1TaPqnMJe5reE"
    b"8mxIh//MsqfB6KDzEi62TTvxmSnVELRHSBk+P+6LzkGCYgfl0rgRMPp4Ftght2KDH7C0775CEwH1GkXKm0JBHTPJIG3X2PF0bayn3BcuaNP79ksP"
    b"Gvcwfo/FEjPRX5uqv0Or2ymAqDhYWHKLLoQTJdksR59lsawKW3Y8vTGOPntLYxoXcqOjZmN3staP/0gxRtaiABGqgTvbhy6wB320TZYngYG0jxZ+"
    b"TBXs4Izc6SkG53X99qB3WwhABwVm2cR4fkYQ+nBgupAUWaICOgYw3DMngWna40LZEPBcqVSg0YEvnAoBPKHMj16rZomBjcZk6F6Py9qzOEcy911I"
    b"7Sbz0fC8vpngnjFFz8dQagXf9WLRvQBKaqjj9qEKC5kvMD1Pc2CZbSMVkb41An0XV2cEvGBXJ225l4hYDacjjQ7XWvfOiHwCj325vhiF7YPh6/Nx"
    b"FoIMXpjysUQySGm7dZKDEay6cbu3wh0i/LWcETK+YMLM7hEZvbomMfwy8P2+5MsN2AZyPlPUUBSH53OChX0Gr5byl4NYB3Pciomc3+Rr4HjDZMkU"
    b"vKEnMJuf2U3b46FQOdxP0pIkSr5sjgydBwbOeJ0vHR/K+34eoLWS0C7d4712fnHGPGOUvxW9lOR6May5YYkVtvMgaHtJ0jBy572PvCLnzu3CUapr"
    b"2w4LhGWxtI4mFeM/n/q2g1Ss9QM7aqeTCqhAq63OEh5Y/DoAoFpF+De1Hb6A191QdndFo5O4tr97k9cbdhyGZwPdaG4vXic6iIqIU5+u6oLIylEz"
    b"JyXy+aDmS5W/YYnjaNG/8F4wXBAexuoJdNzwT7KzUMlsGi9H4t1xLW82WDrsFbjK/Cb1Dws2RzMJcJsS5iW2Mxt1O9k3YPhi9D4UI/lDmEt4di6O"
    b"bzWtxYi+ztPmPP9kVHUYaofViSNtmfGkQzt91N+3b1URzKyCVjUk4KRjb1wpS9eyiVxXQ0oM2B2T3kwIeTypgrlN8T479NwsZbZwaIVkz9691piP"
    b"TaSl2zFgFgFbkDmrwBYRpaB8xEy76szfLn3FlO5fVwbueXLH4RNe9S0CpcXyBJwrtBZiNoZaTQUCF5MHMs2jhT6F66cIn120P3UkLa9ZkSkjXZQU"
    b"fbczUI1gkNAPcwoOUzR2lFPK6BhA+KyipGcLWn4np1sMYVOx7mF60n9CfBKSp30qE18hpi5nyEWk1fxoiWp1pjAcc+EpigEuvg64Y1+GfQR8fpv7"
    b"GbGv5v9D0XksOgREAfSDLPS2RPTey07vRBdf/7x9JJhbzskwUzggrJRXTD/rWxXCPNt3/WmZCv2OGHALmFvS3/48PylOVXVuzo7Z4AbjOkKKdAdj"
    b"Bs/Pl9AUpbu8b0j+IT6fA/cjEfzJXtUlUws5WZafyAcNdAUqCT7ftgYqctBbW4Le5UUFp/17a5aWwwjxmtUG7heV6gyvTAABRaVlNePTV7jKVLUM"
    b"cguqlQ7C+A4ycuj6YiYbHujQDPrMJsaQxIMZhNpXGp9OiwoYvuIXpMY9S/fK9b9cAVWEzAgtSICGyIuL6MfZ1taxlnFAWcDYzjOJfrdcOCnZeeUe"
    b"BcAmeibbDgdSkUN5NOReahcL2fY4s+J48lM2Lcz0Y0ASYg2PdzSreM177q6hOfeP5dL70jfpef1sGfwCl/sA+1fFVukN4lKSSC191nNFczp+xNFP"
    b"8tKLHGICriq1hXPTRIH/PBfEmZZVSb5OATRkfoe+bIJoj5Nib22u3HZM0mhoyqYKQFMLWwhgb3zduDAQwjts7u4icGMS7GhA3X2UpuAX/HH2Wycr"
    b"loGIBC7UVyLxLbcZSz+Laxa62ucvbq4FMMTgLDiCQilqupFEI1ZCSIp+3zQsjDe3YWacnDWHdlWJUfF4opi3lqdBPyO6X8nsDWMSSVL8RQaM/8ZA"
    b"vMHKupti8wl9WpMYqf26EQxEKIvpMBAG121B8DBCgVU1B7NxoutkkbUuQEufCHHiMyMHZti+vS28JA5GIwb8mWKhLy70oeAlbfYhDeknsv1x8ofm"
    b"vZhMLZuHNbfBTofP4XpfzhroJeRy8OdcvIPWPOShtTjWtTupA0Dw0v8EESXPnh4IfjUJERmGSNKBsT8u9G+Sfsf3Y4GiVCSgzH+gmPX7jPpZo4Uo"
    b"d0kE4H4oi9h17v6/0UCYdSzfgkM63TFHP5TmeT/ellSDXZz99LwgsC51X1KR1RzoUydtz7yF2fn5Pl2dZ3AZ5vjC4w5wqacLe2r6n2GWQqkkmGS9"
    b"kjI0SlokProtgAqrol+tch4oDVBMDE6Ya9wzxXuJmEwmFUCLquCkUs1Yu8h6mqFrSjJhuPRNjd90EOVeGZ5JPjCRBL4cXOscr4yTlJWGzO+bYL6Y"
    b"4jjpSiV2i21Ql7folzrnOk3bHZbMplO+wHNrqpZe3McO/p+Z2PXaIfTYqepJR1d3saEuwvsrFFJKz2qQT/jkczV1wi9mSIAHjJyK2xfygs1AT1bn"
    b"42BrXyMX9aZBwztOwDKhRNFNHsLFqhuz4Ft3E3oJFs3kDBdx3EpEMkwsLBAMHkG2rYsVNMsf5HyyyNSEUezmRe057oJ3zfS1lgfcTz8Ohu/t9fST"
    b"WepNEn4ez97AAHM/FdQOvsNeuxYsZlrgaiXHWoLo2By81RHgKZdsgIoo+84ne5Mu1QXnGDfz6paTpb3CS+ntecUphVGsdRNJp/SfoDcdxviQ/rWv"
    b"Yqtr0SanH9vF6wxZ64O6hAnAyP/rKZ8umr3Xa+G2/33Cm9xt+bHns670ULydKsk7AsOvGoAmtVU3Xfvtyf2OxidCh7J9lfZnY+w2N2RStlkh+VAI"
    b"czAAt5xbNQ3MfZPY2MRmB2oEhg9T7mWVd1MiCAp4IszKGsSz8OIPLSLcNFOq2HEpZJslSYch5Ckx43RsiLXcmjMfL9wkTBlo+bgT5GvPYY/HjuPV"
    b"/WVf8CdlbkgeTHglqgY0KEcujeGheCh5o/9zBO6hxwem0aTe/JKPKpWRoETHCDgDt/Vrwr0J72XLSPhLAwYYDErDR+AM228wp+Sg98JKXqkP4KrF"
    b"KSMMk/hFo9mn2dEP2o+Wwv4Tt57mJAEaVlShT+TYFvj8KY1eOh07esiYrX539SpKX+xVXRETZ/Ajn8CqXu/AqYvGeSp38G28tX+xdb3Uni/S2QVI"
    b"+cnTfu+pnaDQdh7NEaVziU7FyUuIfQAJs8BeNsVhE2egCSVs8C1Jvb59AL7xfDGgLlDdCGWq812qFVjVKtS7U37FHpl9zmIjjm4E9JgopeWqoooq"
    b"wQ0Hq1Ary5UsKBX5UjjaR/5u/BLHLXo0Ciiv3hFJOIjMoqUp2Ox2H7qLmYrctub23uVzPj4IlLitxK5fNjGxBme3xImFISjUWglpFJlnRyMvciTj"
    b"D0k8v/9VL34VOFri4MTy7outVclFUB5jg4a1mp6S+Bmg8dtiUFC8kn1QCA8SbFERMQpOqGPY9ja38imYk0wSqQxbL9E+qWAkQ1r2QtvwIukIB2rj"
    b"XL5hXjDGgztpND2i371ew9HL4F3JquPMnEnUj0UgS+KJaNGnV75AgxzcnArGLDrPgMXahRLnJcJoKqyO2hZL0bhoI+5WYrrO//enaIdK6rKfCoM8"
    b"wiWJ7CbKoq+AgM2bFxkLPWiGKn1gio9oQcnirzQHIdTOhN/Ja5vIkwPgOTSlMnfZqu0rM8/xvZSqXMBbUM+Sz8fSOQpZn+wxWUOKjKTsacLZE1xY"
    b"TaQ3VgGxRcSxEoXuwfxrwPtx5DAR7sCvA0NSUutRbjaFjXHh9MM3Zmnhq4f4HYKqgn1feARk6rfbP8gRpjEM562A53JXfojFo/S8OemWQu5qp9tn"
    b"ON4qhi0T8a3hoVmHKeT2wiUQbTXLBYRrK2iI61hCZME+eTA+ZqoBHb0QA5cFavB+8C5WwIQ9Hpw7E7sNfDUn9gBcL8Cd0eK+m5hvUZXF9z7wBKo/"
    b"e/9kX/BZ17oTgIj3DlKNinZAy8F5iGZXRmAs42wcLQgBYBRZyW4IERW1PlVqKjY2didhChjUkwWSZXB9jgOQnPgGbuXvt01pmh7eCpsYTxMKhnvt"
    b"YNI+OXgTbaBqDuHQMymhGR45gaPwM6CmTJHSxNFpBo9VSNJxU22WSDQNF6RNDVu1bc/zzKh+LOd2ojIRpBQgdv/vnHb9zu7B6cM9SNAYooN9wLwM"
    b"pJdhREbGKVnGXN5oINmfta3Uj1/HeNwjmp3TMt3m3M3nB/N2+utsu/Pt/nvNvx4D3ELh+3RzckP38w+h19++gEl5o/sYCQrOscq+fsPg4fznCnIk"
    b"waft8JWE7m2ftEzUstIdXMh0izjbA7lRorsr3j4gY7jMNTeHWsdHg2HWl4GpD38ZGrNdfmknv/oKWXmT9ku7Li7HZOFaa1wFx+FLukFsClqd6IGl"
    b"A0r44J3UFo/2LR422PBLg/Wc4MshPV5oaTjNX+SAz9rE303HrROoBeD+KyHN8Uy7NiJl+L/gbISgZ0p7WVQV9ZulIBGBoQ1ahfcRbr4Pebltrfe3"
    b"5Pmy6bqWWKbkuLqVZOEDseL9WhaCI7MWN/ctVQKIOJJsiraSNysuiKFwLQK0qOcsa7Z6Oi8BZARTzR+Aoy0yktWaTy9Wkm2GZWWmZo3VX8LVql9G"
    b"YRclk2hrNYPZViERaGTVbYgbs47/nWXl5v790CuzzgbFwY/o++7W6wDLA5lQjTW2lI/dcyJ4p9SF9DfjKInSNGHzGMxKM33YcAMPSG+95fRvUBKa"
    b"vfq8PA/zTjovAF29WMZs/yiyaq2rO6Ij//uFigH4Mv1UxBp7WYBJfGNuKnu5Pv+G0naHP1nWJt9Eh8Rq/d+NNTbLpFlD8ztDc0LNyEo9+/zbIHzG"
    b"3rjxF2HMh50e9wc22od0zDN+nPD2wFjDkx3WWiZB3sGw4XLssxF16iqrKyAH0KUwbk9JyDQiM1p8r2bFGWE6OYfjsQq4/P9l7wianVf6ea6LOWj9"
    b"/NDKnqiV5am/w+jssKg/+62alNXEJb2ApR9v2//e1h3UIt4HREvggNr0Yzy2a9BDMThfrswj0OsZpQ2er7MkzUrZLpjfhTqjE/59LFSjmh9uCVIk"
    b"Z3L5Oxv4ssRyreCgDvbOWl/zgbFkTWt85Vj2pluEtTjD6NffzEjSSWYeEMQCEdRIRBNlEfOj+nAhmS57mEhcEcCpvXKAzKRdxu2QaRrrDI9aEJZI"
    b"bTOJWPgIzlvVOw4FG/1AZbancCxToB66jD6UuO9fv3lbec6zT+VQiJqWB6S10ErF1edEpZGsmapxJu4ZdTBSsIGEeZ2ESGGQ6+2IpF8dXClfMLqY"
    b"jIeY1WZTFUO72XKxQ790ZXrNxp/UiR2/HSXqUsH4HfMPkeegLqoBUs3W6n+pkmuqutTV4qLH2sw16SOWkZ4/IcGgLTUqhpLur2oMYet8WlxL7p6C"
    b"0kJb2irbrOFUyXPA+mYswp+4rCvK5RIY72hdhDYL+8PRbtDk6i5m4343zyFGRwBBEi3zmRiSGcCyQ8mX56VSMR432kaD5Jt2VRAJ3p+mAHCceOI7"
    b"R3R4J68b8sVR5PdFC5DOJY1z962QLUeWRw+LTsoBCSo+757iCyY+qaQ/a4OULCPGC4OZeJppX+0R6P5YlRfZRsWE1QNSalKR2lY1ZAx86wGqINqf"
    b"xukrmJhUdU7olpBWO5bhYboQdASiWoRy3151LV2boS0bd2N5gt8hWENZgaitlEx2t2fzkJLUhy7ei3leLfKGmYIwsMld6mqa4jctpS1jAtC8KcNZ"
    b"1UiwZfbD2E59iWKzBfgQogfv1sJ7QGxc34YPfNAT9l2auDikfGjDbnMRqM+muxWtJvPZc99qh+1A0PkUInd83iM0chcudrjomEBKFL4Pmq4cz04o"
    b"ep49Tf6c/nfRliFUGST5Nun43L2n1Z6woNouajWVZTewrKl23pGhfhOb3U5p9kn14Bz0cMT45ncR9LnfXX45Ys9fRob5d2gLsum2T+2CCf6NqAP3"
    b"eNqrToY0t0q4nIAB+7P/+mDbXeSEnuR0kmBFsxvAmYLFgE3YWucZ5x9XPFnv6jklB27bpDvAfSyD8g8DL2SZ+jBbrJhK7o+ma2u9f3ks+y1UdUfg"
    b"eQXmhIFR3KxF+PeVFOp2iS0AL7d/MYbyJsECOUyet1UIijoqjWChNV4LYMNCqA8L2XqTsZ6kOYE4jtrKe2ByV4xSSZuer28QJcL2UT33aLYtRvdT"
    b"vTrzy8UbMjTxyzIyJyNJtjkHrGMNqvU4ahoCt3jgzmNjrOTuejMstxRyXmxo8xEkt/aux53X6OTIRzsQ0GIJ9NL5sJWDF8CBjP6sz9s07S8cGvAK"
    b"/cYZGwErb3Ip48sbGCgVa7ixXVAg/lq2tz6mdZKA+BtZTCt4vkV4jciW39aqTOUodc+5bTVPAjm3VHPuOzZu3fjTa5wKqjl1mqOeC6GbGXMYEfHL"
    b"Nj8uZZmm7GaDueu3lT01TVs4f9iBDaeru2lR8e1KuPsobXjwQtROMsqquhLYbVw6ymlahlVzbEI4l/TcGfsOpkJ5vDVAwUwFPIM4VUP0vCKAwKDV"
    b"pPf1dTfvNM94LecuyQZUhD3HHSkFlKbX377MmfK8xIkgIjJo9jnicRrcl9IWfOMX8uNxWMquWbOfXV7+Z692do7BtTuq4qs3bqly3KCddT6fX7Pu"
    b"ybJjXc2NxnUAhyXIzO7Rcdt2hk8PJdF6ghDJybeckAcBgPg+/UTqC7VBpFVl33ZfzInHI/O3UyX43vO5PPqn5Ux/Nb6dvY/INfB9LeR2CLYF+8Hu"
    b"O/SmuS6NtGiSyfIDJrPHTIORMuxvJFKptzp9q+Re/7q9TAlndQgxi453btJeWoCfGLrIq21zrXvLwoEnsnZCOqMhdyPTJQdYA3YUZGIBAWJ+dSmN"
    b"qf6ae1aKimghImSVRZM7AtwXetnQ9cHKg0NpNtBAmAbumpcYp7zazjWXmr1bj18z0SBFq+KtFdmGPf7kB4SvDK+9HNje/JynaiEeYzq9zj9Kj+K+"
    b"lRHoUS6fbzzfzfkhuolrvuZOfi0/qbUg4eI7tDY8AtkyMlB8DhINo5RxJOHs/7Wn2LCy0TFmO+SaXy+njCkJGeU+rftKA+jXgBVu0ciy03ylOjjJ"
    b"GHb5NucK+LB+dUAF3m+1zAggxTh27OqNBC7YHIeFvSbNLSRIGg6gVMcYGV1AT9q4Hnw6vtVG/XxjwMDcDj8SIPWF+GmFzUE+cW0cZfD6DhPius2F"
    b"oAv0GUOVMR0rRND9ct9N7gBkoUwwQFHfIhqQtXYg69dNca0XV+Om4ZIJQNKLzeEQV5gg0JjP8iICP4IlbsEqF50wz0byKo0V4DfRoyRYCBLjMpDQ"
    b"Jkloc5DYM/blaRxysvu+fzd2N5bbF/sIuI3g/n3ybnjw7Ikx/NBjxlW7/m0jCCO36FLtpJRQ/S+XluR6dZPTb7uzht0gWnrJWuD0woJZRnm4VaFN"
    b"RxTpwNXsP59UTPfWektz37JIvDL/I2mLMWRxJmToZiXm2XLPWfOpP0ANwm8X2I65ISjWnTcIiz5oewiGR19YCj4pBJC+MEUP+ci1Dzhb/kWNnuSY"
    b"rC1aNEv4k33JdgWDkzIdzkhdIkbiPOR9nmjveDOo+Jptr8FTGygmMT/4O/jOwXtjn075iAObzCfzvUJAKzAd3lgbOdWjMOgbryfw+wWXPM9o3HZp"
    b"VG2FA9FbEA+13YyghJuztXLt1Ki6k4qg72IISm2SlzikJSNGAC+HKRStAnfbgpQ8MrlIzgD/6ihSkUSLFNHveTDh5T051OBlB+Ji3LSZba6e01x2"
    b"nuR+NpaYSBsiN/cr4YfXQpiVqtkBetEshqrWAwgm90KAYrrRIihu1MMlKmj49iEA4EJAYMUXEi3zZdY0/yku4afi5jGlGUsGXMvwJD66kV7PLBXb"
    b"Tof2pkEeeY0jdn+nPjPJmd21Wbtbl5ONVIuXb2a+soU6+ur17e6Obj/qa4xOR1Hjra/b7YE84bOrptI6UWMYhxbBzUleFY442Xl8UVS+Bn4xqOHl"
    b"kK/lhGMi+jf9TOfjCVWa2LL+avxs6c7bZsIkPAo4g388v7KqSJs+JnGo5+bnRw/fUvRKmmSMe16SzNKH+0DfPR/5uVuBDONqxzwiszp8s0hfFS+X"
    b"GRlavbTijW+EJT9sWeFbBFj5HDJGwdDv5kUn8ZQIeINloxrMVFHDLK/VtNZM97UD1pKK7wpXr7Uvs/wh7B4W2cx3nolAUuUQq1GtzNogEt2Qf72m"
    b"kGgINIgwWe22YHkvNoxlKhWQTkg3lZoIgHKi6VCgLkY4FZ7fpY2d9zIyw8JS1LVsfLiVRz535OgGwe1ZF1h+VQ5B/SKYTHwqG0ea56AyupMBS30I"
    b"87h98IpNFc0aXo9ZqaJNagKY8vY3DD1aNB2c/HgLQIyiofqtVaCW8p8FCgzEQJCjZwRZuDYDnSZxhpaszcbCnPb+caER1WHjmzKFbxOYhdpsA4PU"
    b"M0qPOgQaqb8avs/gY3scwS8RiB0XwQptedDlpJX14ULsbX7Bhl4pZ7SQ9S1DrOMiVxlq/0uuHZoxbwEVbfmwEndxCAhGCryXvhkKD9rTZt9jVdDn"
    b"NFBQI4Vj4nTmmFtWiy8uG6dIhMbgLdkTGtFTETmI4kFvIKfiVMhhQX2AM7UEkLbV3KwMSRkhhVQkCTgGNXugU5gWtEFK5NXuddG+evlQUSRl9vWz"
    b"Wf1NQHTnZ/EW/peUnbVfK9oaoBrQ2V7ABCldqbLSB1bJmHQM0CitNDOS+WPGb+vgl1M16r5o6hFAs02Igk0UCvLcJLEOAHtz14Rgay/4Cv2LCQax"
    b"WwHD+AyoPZ1g7Wx9Kr1HEpXjZt5afjvhq8AlqjqujK8ZBtMGMiPhoQ1rhLbAKFKMVtPf02353wY1XecnezhIxB4WLD2A92oFzRfka3PTw+ULMvKT"
    b"i18ldDWrlXscSao267dYs8/OmJV2XfIxiqxK+loLHn9/Yvs9I437KqyedoiLduH3+16p0s8esdG1RpDgb1qrTgi+smxJP79T+Xk+COqDmZxwJY3E"
    b"vNTLipzXlq0yJia4dBkeQslHOm3h6yg8V5vnz9w+ObV+VdJ0+fX3+82KXL5nTTlSkM5kYGoD+SATpOtt3fUm3DL9hQuBOINuGoe/EezpXZh+w+SG"
    b"k506nC0qNyc9MGuhqQ/XcLXILqqS+OArJDdH4ib52rl2nBcwOge8krlbmvVRwSZDzvQQN1wuiEHuIEh4zv2qHW4BcPG5Nk3d2+cx0mNo1qYTY/kD"
    b"4tfwwt8iYBPm2QcFEi6Z9pYv/s4xqmhAnWYlFBGRnVMGgp9zi9/boXjoPotNY1esLCTiCWh54LouB4x84uQx6KEnN4cj3M1iMLr5nHY8pTcYkw+w"
    b"qh0mZBMjUMesTiV6QqhdHYAI8XwRpEZWzSg/XqpG8MBUbzvJaz5BfH1qA2+GDv/CrUrNRaJ0pG79VmoRPkb9n9uppXcghsGYK9bQvaQi1d68FfpH"
    b"LPhFDAnY3rtv5c7ILxLM3rmq3eBFOb6Kadd9F6Y/WZ4NpqujRBYT6WQJERkAhi8Mo18tuCW7n+mDzvIqOjKR75RYfuBnBu/CYJ0zHLA79I0SqgzS"
    b"hffvyIg4imifs8R4MxhGq3jsX+/BsO9SdCrDLJVE4ZsA+YdhqzbX3/MybNpB3ZuIYbnhX3ZJ2qpvvtxm7q698wllWe0hxso36EggAHn9rF28rXWf"
    b"pqHOrBrbHTKhyLk0nuQhHkheQBHT1Rvq3l5ru7Kch23VonTwKLRDb9QlIQw3Q/HXqAiGOUzGVIFX0dIkzSwA9uUPWjdKu5FfQLH1GDHDzKpY+kfi"
    b"FDtScy7DCho3N9KzZnehr1s5AvOWxTm/PQrF1yiRlzzTl0QTfRiOft1SWq97wacoEhSyY1byGxkUlH7f7iGJzxGzV5RHqrRKU3kMQww83xQaerNa"
    b"M+UnsJijM6Tro55uflbNvERQiCORQP6fxI6hQgE0rnj6MhqrFXGoyxPeZKe0rJzXH0U4+RcMuf4OFZ0W5D4qDi6Fv+4VRQ12cguL6EM4yoV4NbO3"
    b"nQqiGL7O1iKI5sZv22YJVgPH7SvwEQS4BzXzCB82U2ZUwM2plLLo3GzopYz9dneX/DqaFKZk4AU9/0NOZEemt//vVwQ+v0Kt7j3pl++M1FmnfAmZ"
    b"hW95rn51R/AmOWk9woOpds/UVCPmjvSfHE8/j2Qe/Cco7HlCeGC+mYAeJM4TbVXHPiZcjg9cUt+bsJmk45GAqTehA+HCgGX0Sbv29zGruY20X2w6"
    b"lDzW4bTzp9k/E6Z+jzjId9eKwmay2fwoCe4uhAsfzmLwb1no6t1iwzqU8ZEVR8/iGfKrE25cdvHB1QnnWoD8HlEvOVKPPLTwJfs9T+WTieh2S5GF"
    b"SJQY3I4/gZAhQPw3u4zrJYhsKZkzLsU0NCzb3wcsPh6jC8vT2uYjkvM68rzhVnZj/0THnkGJBInSnaXwy63w1yHdW3DMSme50Kvj78a9ureoO4Jr"
    b"3jgV36+I5SY3uR6Wv5U7PIi+CzgTBIOYPb0kePiLU0pTs3Khh2vjKaQxKs590H+94mkJNWP/M+XFQnezfLm87xOwybEyWD/zMDH2Bz/5syW+sG5l"
    b"3IQzqPbbSjazg4ul/YndCcukljfj1xivd8V0Pp6ACB3iFBCHLPF7yBQHbcyDZCZZgurQ6/8EKMmq3QeSUpgDTzMdX9wfYYSFWI04FuLbw5Bnhr++"
    b"pEI08jCMo+fJSHxzoIIfqPPTyyykv9I7cZafjwgcAB4/Gz8+H+qTDosSa2Pci6Hjrx77/XB+ECI3cQQG+jxHdGlg5mJIdJkLLORNSVr/j/jP2yNH"
    b"glmWV6RSkGb/FiyxJ9jJ1uH3/Mhr5ope+Hob6ow07yvxWN3WzucCTHV5EyYJJGsPxODpkCKbl7n4JpTFTmmcQDuZUmfj3SDS4SO4JHKv0r+iF24q"
    b"iyGO1399G8G/z++U2NCyN04hC9APTOERpld0w2KzOgwl9GuL0MO9DwRkknwm7yu+kpz2/ZXkmwSQlypWotaP7oByc2pDRSfIpZZcNq3a72aNFWM9"
    b"jZBEDl6EnI+eOIKyEjpeVZRpuULqlII7P1qDu63azjw3xQbvvuDxzTOcnRR9qMKtKOEUd6IcU8ebf144hER04qgD0xm4K8O48VO94WXX4kpRnYFd"
    b"aK1bxcuay9Zpwf0FMuAllYRujg1IkNd8kVsfOMD1BkwMQQF/PQAD/yCEIcT+CLsLTltWl/Vzsmov4fv30+WydxWyYGIF3y5V+xJHOR2/+imSouKV"
    b"ZaG2wNWzTwutedLUud+M2dZVTmclxJQY5X5NDYycMToXazymMEStMccCRrT/FrGx49k4BsXInH2z1BBxU1QlMiH1oLVfyrdpzh8ntPStitjkzced"
    b"swn1+emm0ZIksS3uMh6S/q2+RN2fL7FDS+OPnSr2j4oBkMwaOU3cKc2taNnBXm7MUYdMnedWwvkgDp8wQTgjFlJ/GpEV2w7zoE94eGriJBdJnCZq"
    b"61rC1DjFdz8XuHJWYkbXkqnQgI0UvVVUSjmgqmx3XLJU6m3vo/5an7AMJgm+bzzENeb3AyC8FifUn6Wiy5hBZM+d5oAcz/ShDM7GE2zjWSx/KnVq"
    b"xkMByh/7iTHTYrrhKFgWEM5uUEKVhGf2dCFD2ghwnFMez+lbT1iy7IFzVH3/+pJbKsdNXAXez2xvH43R3mZGxZxMJEebHgsVo8wm6vf5YGkHAT8O"
    b"zl7ir/dN5CrjkEDItJCiTRqT6w46NmhseaxjszWSmzy0ZZTjXKEosZ7KyCkJ8Oz054xGfZ4xPWWUoo+0m+qKuzdQWGlnIOwfO8hydU4aAo/ysQjV"
    b"VVGKSItJZcuCes2dSb0lcXMlTc1PG/0BnQfHUkfXekjWj0mk9rRTZEfGEYuQOIJ9O5aNRJiZM176EM/d+GVzGlGaabi/fc1mYRmjnwPpzSdtZNrs"
    b"utK6fj5uDx6M4l3lK9R3CDmz9v+nwZii6eYTt/84MYLS3Rl75sy+I/3Jq7Kqmbv6sOba/iIMq6Uu1zZ34NAvj/ZKC18/IkhTCcx0iEGvVQ+3a8qX"
    b"vHprcKsHMT81+HRV+6Hr+g6BxQHuh5Xux5JSBtGxNBcqyJA5eipi+vLMZlWPhqJ5rjeZzYADp5wX6rALNiXzgPcMfUq0IrvFwsPbrRZqo9bsxU+p"
    b"q+oHYcG8eN3nkkKN9m7ldAUvEHLhAzxFRJD6qdJSDVbCan8S5f6GBHZoVFbEJsSM/A7obUf8EOUKVwDU6uUe7LkRfDE4gCvIzzyWdK4hEDt+4+vt"
    b"Qhf7O+yX4WNKKueGj3Zn2FCMLrdmbFi+Geg7mzP27R6kVfsiq1RqpyRhn+xQI3sE+IlBCruPsFA6v+dc8NYE6mUg/z4q8QzHVBVnXs8B6vc1rndM"
    b"ZW/VGiS+KQaDJugb44dkFcnedYFgf/bpd2F5C5X2G8l1U7EASnwrT3GCTqTi4kM4PsJa6qZbWDPfr+2zMXtD0m0fAcUcj7YA+/SKtPfT3g4ANOmW"
    b"BvBo2fuTHuXHCgmY1FnrTSDsLMgQAH/e66e7fD39TyUCymzZGOSwuP58567bf6tN0Qrpztly9BCBCzjXQrtg1ki7Yj992nLvotYhMK8AZSGo3x23"
    b"hizRNNL15DDujGGtqUo5sPnAuDdNk6hS/gVrET+PRX7LFyPjS1Txgpa84LGiDnDdBCWJfFPucp3OwR/7RwKDmcKBu7VyOo/T0IpkpgrSkKVWdoFI"
    b"QtTpJXKhfVhDiTT4vFvzSRskM7FlzuVVa8SHWzzzSZ5s8ENP76nGYxfzJN+7ER1MJfOFJWX3VuzNCnzK8FarTYGGPk4nF1YEUH7d19XYavC1NU52"
    b"JGX6WR8BrvniUWmF8s1mmj7wxOHpuCUUsO8cvBG22Erp28F0xyh1UCD7dMs61yBeJpxatgTicoVhjYqE0nENegUfZB1qvl+dRSYWuz1+RiF8jiAX"
    b"ZivggeSXlbdLRmPnxryKh8C+MehpE+kzoOgSTZUR9Ci8t0Z8tyNADFAeeYWyCuEjiz3PredvrztJM7nHa5vGNbLsl+KtpCkLjO72UmBEgv2gTCVC"
    b"HQX2PsRRhVUskp2EzOSAXJJOXmunej8VsOh8wKVj7g39PKtlMKohXT13oR77KEsQuWdUp0REBZ+JJ6XqSnid+h4Lo23Y/amoZxZBXcmi+tPjLq9P"
    b"tKHixn0YAjxrUs8tE/2NWhAb4htxBhdNNpoUUW+h/DuddehzFmZa4Hz20PD7pYEggACmdl9SWUIgo0JyFtpibt+qagSMnfzK0uV/whYtv9AtJQE3"
    b"vlP/uNhmvM5E5o3YlDiBPhVM/s+zL42V0LXfEn7q61HLlavktV9GFghQslpy8vu0z5tWNqBvV/uNDkw3wZc0jgHK/jufpBa/CEF1NL9qB+AVviE9"
    b"mz+yXzZFF84aI3V0x+T14F4dAZG56sVByFebV93DPF4I/Y3379F6gso8Y7uLFNFguCVfRY1i4YllkHm1+FH5QhHVzenpIhacuDeSk0A64bGMbwNr"
    b"m78c9XP761JkYbipqNeerkw/E/RrybJjL03MHU0WKZSSsY/9Qcf0zsjwR4hUBkJazZLLHlOGpPjquk+5qQLoOdQu5Jn1ekYbHNnPi21XA5M88ifr"
    b"93T0u6gzM+06Fg7sN1524l5KSDZ+UbXthM7b9R3u21gBa8CIUflzyohmSieJ+3NWT2d69OEyqLwpEtBqUSqfH5I0Y8HaDV7FotVkxm6c8eZPzPK7"
    b"zpIlnRlS7VziPTWRm2vc49RbsIWbth++4wfDL1zrS30m0G0nb36iMkl7fuLtz+hxUO64w/R1tXPIGwKmHq775RWtPqfenismcUm0uoPkoDrTiVWT"
    b"/Vr+ahmGPiRg8N5v1S40iQKGDN7iUj06c7cB9orlh8oa0OYV1rpejgEI7BLJcCTdDVtsLrf11TUdYTZEj4b3ZO8bzmlAhu4RJn5YzXfxw8SzObHP"
    b"5OLh6YfNEEQD93ePnm8zgecCHuqqzXWTOECigOinArqKGQiN0jtaBhkSM476LTFr2fkp9NppjKECBYEiaJT36lnV2uxcqP2GzRUM2vufizEUu2pz"
    b"DrcwHlj4orW6NBbFSSazBKUhg5pUyfXlpXajwq79hEgpHP1VvhnhUSn4kOdzNqbJAm/u+bTRA/eBV9rNahKjcHgZSfRNJL7GJ0MNxba0Gin0Hkzp"
    b"JZSnRrZzezIC+ZfvHS6YEQ0gl+w4MRP3PjR4OzgP9hg5T2xIUkJVYlU8aPN05rQ0/f85g8H0GaWOCICieDBa/aR5ZKo0tP5Aemrezth9+ggMKjVd"
    b"HZM/MwIoagUV5/uy4EdKbGKNi9dgcAyvSU7mLPBG+NG6nkmbV96ZWV3xnc6n2TA3XrcQBiEKjk2ElOK0joAewa+iWEqYXqp1tjjDkABb8zKEQxsb"
    b"f+RGgyGHvwp6vS48jsoMEpy3utg4sVUux5ASzkzV6mhKlsWgT/4kUoOw7KTtetXN/PAlQC/STBflbG91mDQUHtyEvrq0hJZ4xSWdLnsiKQxYZkTY"
    b"sAxnhfPbNCtcHJB3xLXWnXj9ewWK25+Xj4owBD6Yn5JPBO0Jjzr0TvVL9Z+v07o1ZTvw7g6AccK2cjM7C6tu7ZVj3WcGl04/Lf1hEsvq0//KPfZM"
    b"ZOsO7aXux9OJJRpwmwpSe/9LY5dZDtdKVSqsrGwwVzd+LcuLeNEI6LprZJoArrsM89lJyAHcwnFCosNYXHUa+X/zLbCmmlmogtM4kUfLWm74SOjP"
    b"BRdjgPHfx2vaQaDHI462rqHqreyOIeZ/85IfoMEhQHfy2LXT3Oicw4Ogwc8JaOH5sBqaAy1DvV3HJmVK6j7V8YVyCEWNWCnD8AbXSHyYZBvxPtc4"
    b"i8dyPXVZC1vFl+7bkDgcw1lEERE81Z0S/20V5KSkxKMRLfYdE2aoI4TUF9M1ZFy8zMFSHFGaiXW2keW4PetIawoTU7VEgBQgwc/GcC5ihk00PelT"
    b"nWQkJklCJXTOM0HBoIs4gyOeEeWceu+9v8bzwzVKTjjSJ8CBeL0zE0DZscBVUY/ya+HG1qZ4RSaIoTqXVT2kTMeQubnKsXoyI5a5qk1uOfzpqk+d"
    b"QElkX13mfkLZkBJaLeimqHCr0wa4fuhN69ftaGoeV7goKJQomo+dvO9sTWmVENj3RGJbp4Dke7vuAsJv2zj3Fc3TUpFhUZCiCyUBVLZnFCVX6pjr"
    b"vZGWG6ezdoDe8iyb0CIX40t8kkdESeWRO+EyMasqjSl/i7P4XvVsib8L8VLSIo5iJlrrc9T29QOqT4hppkNIQAlK+MhWyCl8zwQT+0FzSnSvrfOy"
    b"4UrxBocCMvJYEgOEZd2U9q+1PVnFOR9+Q1kf3c4q9xSocBY4HHkl/W4aJvpxikjxW1/YqLtrqO3iFDwVJ9VhwcTPvLa/6dRUacCRUvt7z7P/TVK1"
    b"v5TsnGQhtNr4FtPRhKd9EuXzkugf4mQb11oeBqzO1AwehwUIEtI6jiMNL3wYbMnMCO1bTmYJsCAzQmxaP+8OhEFNYHg6VO99eMrCxLygImFeCSRJ"
    b"ZfeHOIuTcSDxY5PwnVk5UiPCAqJnLPI2L0hzy1FPnnO7JfLl0MnUj0tVaW601DCr5Do50M9eo+teUsvovxItTiRU9Psw+qCu0Uhv2wSYPDiyUWPB"
    b"3z1HckO5rlzOx8/gIUvxP9m4rV0G0nuKswxJN+PSkuLpvPo7+925HUboNp9hz+tSOj/fxiwL/kJXScWhaYoy9UBGYdXHbvggHLQjAIQkdQIy04g+"
    b"b+x9VinzX1VnsJzXbysvovpqjutUobh5cJpiGRPOoSzknTHmLWEIr7X8XWeQ22wZTnWMbF9bYCNKiofcnynnVbGgCZrsbpWi7P73+OZzVnS3G+Kl"
    b"TBbE0QPNSJ8WjJExXQRRtmKJ5SUlkNXrxJTiVWEYR+ReHVeXD62cFBJnJXAjFW7MBSYX5VF6Fd5GEjYx+OacEh16llJr6iuUzDSfk0Cjtyn7cmeh"
    b"WeNQKcN67stdVznpOJWxkBxSUu9AYsrWrHh+fAgGFmGNFfv5cL/QNqbd77SKvlYvZsV9g5v+nJoG8Yb7csZRfmNPq656VcZxI+OCK6MEgKivr5bX"
    b"mL6tj0Z24/a3dGgkXyGi761jYakGky71n8Xh5UPKP4OlCeVGNDclcqAcUeAdWXqfIbixi+06atg6sECECR70C2KNvJPPjFPPrZLfhLimiJr+9zdS"
    b"TqR3n7V4lFEvcT6G5Hks+ox78o8MJoLyqO7QPT4SIp9l5Q7WlKPMqkSjM8i8faALEwyk7ZIUUsZKObt1a3ZB+R7Fd/NRyITZEOBbBaerZeZ0mRZF"
    b"EB7UfyGrvbdUTc/36Sz+qzoYa/2Ynk8+WqdMqleQIo0ziOZf/ERgZeYVJ3/+sAQRhNfnE5NwI9SN2Awsg4EfF2IvTHnX6hV5ipgOwfFgsA+c0GP9"
    b"PyEglPnq/hYjjOOfUGvjtHR5TL1FSpiDhy5WxHBDyfa97xuKpnajs70kD8u7PEztheLyqC2sq8/G2mYrQYVJ7pu0GPppkMhcgy48XbXW8g6UYlx0"
    b"1hRYVLT4bM2nQ00zpkxLmibSk+C7uQRaVawJp1l+fa+3iXAqWWhzeTC6VypCzTqnzCi0W48nqAtXVkepCUPAW7JBus7TXF1nCfYd1D+7/5v1Qm+b"
    b"JWb77jIro835PusxmVkbcRu+vxdmmrz0fztqAy86NaWZC7v6ySM+OuDmTlTYYdLwR8BIKBNk5VLIFuML4DKcdQb6bM1kKsDlmnp+z6x3LmmoDWsq"
    b"IrGAmgMevucJ00LK13bAyI1Cr5n5cu5tmW9/kPJYqH7hzQGifvk1BC1zASzAsWGTyY8oXj/NtPP3BwNutxNH0x5S9UTYJwZ/EXn2jsYkEIDBTqq4"
    b"5qawJvD70ce7yP3ema72oDw/rlX8WhMk/Bzf6OaArflaHq/0HdJt5ff/xe8uJwzujq5LAcNX82Un425uBGLr5tSf8ltaWwQ7x2Jd5GXKOfh99DPG"
    b"0k1ILwSVnCe/807XfvMXW0kP2zY3HTPbJ1G3j5qPhXL5yuF6ERyKTRGMS9yPibS+aV7asYTYOteJezYedRbrESsDi55uzUb1Yqjo+CS9DeyjA6Xi"
    b"xT4VbTvq4tz+pd9mouCDKAag901Z35PCYUjWmnHA/HNUAgPi1SC/NNnVdGOPveBexwqX0te4JPIehoFwlsxuPjpeQyrU/pQHJZ5SZniUTAGDvy62"
    b"2oLc+4EMZQm32egZ1hx5tHkfBaAqFd9jUmV06Q4rxonS+CfGfP/YV6Flv5ewWMcboG959fVcAW/0q0ag6yJt9jzbBru5xFFLQBuPwegvkTxz8DdA"
    b"yT9AeUsyON0lGc9V54KUO199Gt5bPHK3lL0RtJsc4Ppujuj4k0owqFycZ6TWQoVjSjXd9lpQfSYt29TkymeuaLY5ZRPCL3ASUTy3tt+eIBIGDEOu"
    b"8TuvM7dTgJhwGRZd+wDR9Na21LpeBWST+CDkMRP8vxxyef4nqhj7IhI05UUAUIYw8s/J2bxtnqcl/S17BtZHH4OyY0L2umcPEoqgIOL2IF/FCgPF"
    b"WFqemcwVoaB298FJsLQMfEo3dSx2XDETXszGgWJSmVX4U1zE7PO6z7fDVXDelwvMR0/Ivt+A/DT0U2Pf68MBBVHqB6F5o3cfjz9vEKXL2bzvw8Yy"
    b"KKioKgKuWnDqtfhi9smXJPUcuPk0wB1rn20ygqHif0fPfyLa8c9kuO2AkicFvhYjkWv648n9F2Hzb2JZk/MGeU8+65QJLEi7pRu9V7bGacBzXpo8"
    b"uRhfEZbmo1noKpRLvitQ+ObPYZ7vuYfmOfiZ/HWp2w9ZqDkPtDJqIMIXrxVGoYNiezsJjSjNjr2UZ/8w5971eZ9m0Y266/ixqcj51wAP9qsbcU+L"
    b"Ep5Xem9q/cCzc7LMe/2yAp+KEMvRv6+been6UxbaXbwkTcrPlvFv9RtwZUQVq/g8lAiEJ4zlxwDdeCbbeZU2A80w5siwZPnYe5r4SqYReIBQvThE"
    b"6BhBUwxExFgMv6XAmiBCSoDzWNZ4eX/68v4q1yyFvVhlq65waZNhX6XPOhLC8EaLqh9074rG1tqh1oL2eVZZBMfFOlm0o1+lkJMAdYjgC/FTDwNX"
    b"37DR2qfYufBmbLJnFh1vjgGSkzE/Esf3vTmFCUZVW/jEAXb1XXPNx2+rSAo+jBlEZWmOwyOhzl9LHyFF8xgEmjuncNLwNUcFHG348UdDfeVHKS/q"
    b"fgxfPWN/OEfNI2yc8lgwRiokDV14Aqm7Uub0FhpfSpjcHPX/LVg6wlHxM71YSCXNGccu6AQqbSt0aucAy0v5hVJ0anujgQ/pZIxAk/cmLKY+50RY"
    b"su6S8wZeMGKUXQWu2BYCbn644KE9BRYq4HPkHjhS8HKen5bKaLrA8jfzPcxnm3Tp9hYiPcXIhzzkEROvtIRzbXRGQ/AFrl/x8JWygR0ZzSwUCymd"
    b"/M8rrt4Q6ZT/DAHxQEf9tN2j/PH1XjsSMt2a5vlcxdY+6ha9hXf/VkuD9yTeneEh8T6hNfc+1PfP8WRJGRSZFVmsiPWu96GKwFg0JIcfK58WETy9"
    b"MipNSNPno39IMIbPtTFSaoTyZ2Az3HVVaRZlCt4/ebm3pfoF0Pr0DgNEjV8RB216M3GErqodv2rvYGC1XHRocGj41HW23fP66SSwRXNPOhjTq003"
    b"DUGy6IkYyBgfkulaTxtUwC+DgEamP70gavkU33rcH/o4IPpC/UUgHGNd8MwdeJAvovvteBBfacIYTMOyiA+OLRDXL28ocNxH7N8/RSoA+WDQtMsp"
    b"3cV9oQjkp8KsEJ6bLobAsO5ogqUx5otBfZhnxLk1KqQYaGiFNwqXT7VzR1dbtQ0APkdDIFqOP0dfOBO50qtdbc+hQg+Lakeah4wh1w7cBv9kTe5m"
    b"gWupegoyX5mEiTjR5fRujkn7XjopEqvoaJ6jYQP9ZyjSyHjV22OIKkwWuJ7Cpo3XQVj6xb1fQqNuhE0sBFPzZQC6Iv0gh31Rr/8cdRENEjHTE1t/"
    b"k5K0vnbttLouicQO0xcloC/qKd9yIgZJTzqC93Ob9PmB/qIZ9mUAW8v49JTugNMDQVUfeAnFaVt+ijHKthfue0sjvHbkhVxIMvTAbvmDw0a9PqSv"
    b"bdmooTm8yI2Df5y0cN+Zdwo4b5QlSJCiDZMlLJahWGVnfahWdDF3cLJDPICnXLIFcxIET2m+I7AXxwAy6SRQe87Z7kJXoOsZ3i06F6mqJjErhcV3"
    b"HcH1FsKf/UZ7NGmZSYmgoSn49WqdiN6Q+aHbedwbUMoakOwdQRoOIoTF48dz8ONG/cx5j8squbYFNP8U34u2o/Cw0S/iEnf9DW2o7seEgUv97u94"
    b"m+wWVn0BEH5TvClxgulKUXlJc36BNIVtQXvVgzYQ+3HNsKJuvKDFNxihGqDR9MxtQJoTIpe3UyK0+Ro4jNvjD5blJw4m7XLwTUE4kcOMG9aHhVqq"
    b"/NfrhuKFHM0P0GbI+7Qz38FwHFM/BhJ8FF+4glo3QbmkcpZ7LQQlMGR8JiVxzzEO88ocrOcybOznJezV9H870LXfIL5nG1++2G9wbDTZlEfn0+Hr"
    b"sTk11MqICRUUZVEmievVR5qMWWY2/EhjqtMfxEeLiVMt52pTpmcH9LxZC6hhxUvzy9crq6DaDFh/69JZz/0xuMxp1pyQhzwgkGM0wy6bcpnGT9P9"
    b"9UFVyeHzu1CG8yJJ5W7oZj8Rd2IvWbrSKbEksJs1XLXwE735XVGjLfW6W8DiDLG8dy0x4MJxIajuWFk/aYoxvuk5LFsu/GvKr1Px237dq0XzftzM"
    b"Eb/0N+RYpv1C4OI4hbeajprL/BPb28OzsFB6nt7ndHbnDmqwKeh7erEb7cLvAopnmx8cX6lfO/xB0fx1KBiq0xbjMuuz8V0FwlohmW159TW3ni5e"
    b"KQbv3Yll5yYO1ALJCgju3VSvijlWBSCxp7pniDkfIyI+AzXgYcLrxe7z81wDFaB/f3atHX+YoEgphV39mgoQLUdAyqq/Gq7DGEU2cnqtDQnts6uK"
    b"EOED2QOv/9y0wpIeGJWkBFcp46pxWxzIdgAz5YhpmCvfSPgDr27xGPm2FOXDxOkR5ZqPxSvQ8ndRhvPpMOK45V9VwLm4/noMStG1wggpjAG9Ovdf"
    b"0YUj8ImzJXonCRomSTRBHGuR0UCtz69rbYgQ7F3TYOjwg300APSF1qnsj+a7CzS1av4olibpQqfT7MUUZYd9THAvfKftLGouvGZKx1BEw9BWB93M"
    b"wNP5uQk066d7Bct3MtIk5I9R0NDHOZefA6VCsKx/Xq64RQADfhihvOJyl8exr1xP6sgu/EzDJAvqdYPqfdm2+5KvNLzTeTvndGcTrtDiAXGzh4gS"
    b"mqp9yRh/s1UIWeS2trrIyDDbo1O7nj2k4OicOXkKWG2C3LYwQZsc47M3NDo0GR2CQa//DcCBlBEEWJhucFbJ3oBNs/hQ1ij30QgG/Cbbh4yDXOth"
    b"H9EfzoM/bNXdTEGKub+EQN/rL0PD8NyrynRIfouvIPsVv7SjOxYK5qJ2J4EW3+35sNR3zljoXOdxW5Ve5ylCvceiV0lCdQS64PEDx5W1n2bdMNxR"
    b"ztnDs2ehgIKpv0fvZ9DNaYMkS6zKCDelsHaBqS9t8bWEXhKpSdZShxFWBMshYKA2pqE+FWUdbRgWvy/0kucCQn7G28KMZW6Nc7+TWSIyY+3lcrtl"
    b"OVMpGJeTPdc8stygT9Dt0jbptEaxUb9qrNZGokOoxCmagzwNXgvImo3Vl0hSZ8uthIN5AdfkDriDPIBrJPKfZsPiwl7ANIvObLmJY0j8oCTaAxDF"
    b"2s4unzOoIL6GEqpy1Es56eTo32shZpJESU2hGd/ZjUC8FKUMnMyodDdnw40h6fFvsRQx6LoKL/eS1Bnq/pCV98iMardY9hR0vw0HeBfwfrobRmIV"
    b"ddFI8btoDRA3P8/yh+AQLYMwGuVHKgHXPa38u93q0vdLqpW78OJc4xkprzHDHe0qDSiMPNVaDOHHOpxtvcP2zkwR1OAAeEGSougvjC7AUI+cWTnL"
    b"KzcPZpHnbUG/6A09PPSBv25YbkQB/XL5O8K2C8J4ha24B34MIH+AkfYY4Da6XrF1DuQRysaUCxcnVG87XLMxfUKEH8E0hly7bY7htjfNHcXaBtMm"
    b"3FkPIvnoLy6XFyfMH7RRFYNrDSvLExdpOZFBIDMfCfwDEMGpvmoKa7XiYAImZPSkaRZrtgXna+U22gBH7/kvb8Edn2X7TYKqINEOIlmAKXtqpkMA"
    b"9KnnKcVhfamJAdKxfetCQTWqJzLjq6hYuKiRp0Luc0oYCyfoO8XAo8P7LPvsSlbQDm4oVAORZsngHWnSIa69r5Id7B0ICn/pRp7OGitza8HJQeH9"
    b"ox4EssdMRfS6/KALjl/7gPzF1qWh+3mbwg7oZukyitPnP1SUekhB5RL7okV7yg+whNE8eB+BwehTsWSpD7haUH7NVlmzYTIcSYCM66BUvQniKRS9"
    b"xDQcX8XQZyrIrsKYV/6R6ILaPp04mAiwVmGttoS7H3y4zNeMYqXOeTrkSNRpvvnT9AhA6i7w6MNaGzkgPVXBgNT9oyIAZ9qw/eHT+frFZvdNxqaJ"
    b"dIy3DXLt16r5mHER4N9Jbw6Xd1oSy+9pJ4ESRi4VumCdjCLF/8DbJe0MZqgDKjpYmB4m0WuVNVUXkWWiL8WXsI2mBQf3Mn4bIWF7bg3Ptd1JmfTJ"
    b"uJiaaSJOGf3Mx1XTyYHEzvPleqy/VhjzpN1rr8IjqMbhqaBK6RPX0FRdh9IKun+Q3vyW0O3mcGfzdUr8ooR8kx6K0hF61wbP5hkKVzPriUo8SIYs"
    b"ZxknnPDyVVpTn32fSp31J+SalZKxSKEhozzJC8AN6fX2xlmLSPD79Hqy8JZWkPG/Im4Nnv46mXDtE81qW+l3HJfKEFjQpVpeXSJoQvDRbzn18D1S"
    b"uD5ywG9PivGrPy1rN9M+zByOnw/hTwr70uEIGrMIwfOiaSBCCjIFEjbr/xRuws/Bzpqrc20o568xVRM40Pk26jqc3AnkYclQVdFJ9RMLlUFc6PVk"
    b"pDpoIUFS3zV2erOA0Q8ol16FABtvEtCHIMferiBCWTYm1buul+H2lwqf7+/cPVxem6L72GCaD3mTgYDuhyH2GcIN4JKBMj4NVpwAUF35ZSwgiADg"
    b"RTgLHVSnzvAim8hC9crnjM53a8riCfgVuSI3WzHoKUdEijjsx6ExnYxqFW9LfN8gqFwtkPjSZkkjAIGtNkmRf2tzATlVfCjrnWFKVzXAVRJD96XL"
    b"EzjPQH0WoJE4a/9EgUylHlDoVd0QeNblLM6tB8Gs0P2wb4f9jjwOjT/k5XxqaiXic6zo9oei59LLnPbRTKFTvo89VPyy+qQLvvJRauQDNWeivYXh"
    b"QQssAcEPqOHqamXRt9kop7K3nYVYsKp+H5prKCXQvC104GAgOzUEnq1wPkyihKaJbkA1j6RWfUlXlKfpDL9EJu+48wQgdMDw2xPwWZTQr365RgAv"
    b"QLD4Hsigi5BfElxtxNM+TAl6ggxu9OkaIzgetQzP0nf3abvu1oH7NLNxoX1QlFvRWK58lKinM+hlzIb8VQV9/9QwFbF11EeqRIESjj+PrnzU9Bce"
    b"qJZHWt+LHxKCDmzq97pfElNEVoAtdbDF8p/OZOV5mFl3Ay4TDV+qdYhy+dmaWBkTIb1DDHUpHfy6a2y9dGaZ02Ya2phL3M71btOpeqXDI4npqBYr"
    b"ySpl3vgcMiQJ26fhtsMpX9Wmt0X77Kh/lc6Of8ZvrRF17qQgYKKczVNH2kZRW9bKQyibSJYWAPe48zOUTRnFn9r6ssth4U6w9beG0PwHrjpX4ivP"
    b"HAmRJeMXNOAPjwiA/bmBeBg0ugTRg4/s/tOqkN4UNJQHVVA4b8dVLtHwrzz1dRxYi1Kp1Dyele3fuqpWxfmQYb3drydrI5hV3D3Pst8ztcnMzkS+"
    b"AVs1TKqVWJ5KK9+F3N6KPl6OkXio/t016ft6kEz0rRvuY9vrUZbSdKtpl02wEHiToMLvtdipxBQ+U0Mg5rkyymUuHwLhQFBj9DAd3hnwwGzhFfG+"
    b"/SIZyFATKvjAG54DaL8WGBW3gmOMlG9f1mITUb9/LVgWJ54jX+L6jdePSnyq4j/Tl49K4dtvALFoBVtfOsQqmmXtWvDztcm7dL3HUUM0vQIKz99a"
    b"KDr8WsbL8e2SWsvuLZ0sJ/4+lLFsi5nRg+cjrIOHEntmb/bO0BP1GqNoN3EPiSjlXYeQGM9dmR4mbTM3LDe8WqAIX3cEJNfurydoEriYVPzosLLj"
    b"V2mWmYAN2896xr6+8iJIxp+lSWe4UAz0zhRtKseEFfFe3tWPSyl6jsjq13kWiNQVnBXEOmj8kSs/k1u8QtBktPr85MJf+rasfHIIY+0QWobta5a0"
    b"/D3CqmpEBvSEja5pe90pZFXjsmBzXdquKFe5zK15XDHZvJVXv1OkkhKaVXSQEzP6IsW5U73zqaqtXg9pXcV4UHrJK1/3hUNlCyBrwC8ZmZIBwv9i"
    b"Sv7Nb7nw/MvCK/r5AbLelqjQt/6HJP0ZW39G114cWyFSys6xH6ofSVsNAZctthCQcu56e/mQDxpMuf2JIIYjRioTBE2+8pH95NDd+FM6Hb2jTYof"
    b"aa0uFTzh7ZF6aBjs4iB3f5xX0Rg8zD7F7noQhNsQfQ6AP2X4l8erWeam3v5kNsW9nRActJx4YfMmYhR9UruNmnoliaKYI8ADs8opRtlkCmZeqxtz"
    b"vxmKT5hAunx77JZqAy0OoYA3gTCe61Dhk4jyhFT3HTJ3+LgJrmcs0+aBPjFYA/OI15CjuDu3QTcKKLHmYsIgzQ0jdUP1CKk4PKeJZCyFrWB8rtgR"
    b"RieXDJOe7h8ck5IIEQVo7Emk1hW3t81UGnS+0Qm0dvslQ83z2esBacm1WO/A5Fm6WkYC7jjyWttsbCz1qNvsoyJzhjqIk15zlDX9tECwuN1TJzn0"
    b"+rc0U+ctpgO8ihlPgXgMQ4/W/ZchXOhQ4tn1y17z2d2f3EmT5JOVxZljsiH+u/jPyMRNa43h1wWEGxaedY1SFGH7SI0Cf9nIOYOvIXwLaAhsjlhh"
    b"sanyGNDEaja4HatYSuGr9Q383SFTgcmfUigLfZ7rdAZ7xCRm+h0H7Lf7X+h5g3kNHwae86hfnz1Gw1/kQlhSH1dwtRjZWJVoBG9qCywF+8T1UZXR"
    b"MsQTsz8UUXbitBPvENgXcPcgLGuir6ZIgLDLE88bYYuFlhfGZoQJ317MWX4/q3epDzYsTqyxDaPhv48VaiCrvixMK1vPvYoveqQsFpSQxpuV0hIF"
    b"t60i+ttUaIv+klyjWPh49BiBAdOD/1kiNbybG/2aZxrVlQL99Dq1aXhKBX9z8zAno4RaHPORBAL8VHV7wQCpeknMENJDQkp4AhsjAk0V/pjvWcxz"
    b"8SVls3gK0YjdMjOrowZCMu0a+y0ijjfc8PgVKnpJ1A53kL1s0uj6to3wVsmMpOx6LGetT0HduTz8/pUosmvteFNoal4LsH0uONtRs9SM8iNiQ4Bg"
    b"hTEnBZgsL0QC54R0v+9EKHfYbv4Mrt/7ODQFrVJ9mFydPoEAv2ANB+8ldFxbi/t4vfK3jshlHX/fj709/ZsrGzlTu3Id81JR+2xSQOmzRNrVJ5bP"
    b"OWXWispqum40Mf1m0aNyyDCbnpWHdjbuRlJx0qtnMvHTHZSp5og9K2iFm6LqPT3dxF+3nH+X4DVId3wF+Fy5H/xWjqIgt4/kiECoaG8isFyY3rxs"
    b"GynCBg9P1fvYmXl9KRRwd8ACImbK38+qEexX0NQYqvGDCYTAuLLKtC+Qf4nFXN4a4fEY1cybr+XBuVql0uXScAppmCGTWn99BuEvvBIPkjWjN9ks"
    b"Kl3E8zWVJGknQmHW8EkZSvlY0AShB+VrlxKYGvrWQgwdZsUpa2kefZkzLlotiYXU4iCWBoS+rnaIOB0kgpv6Fnrs4j5+RLefw4qL3Qivgr/XYMfk"
    b"GXIbYkieyv14HAfmCm/n9PcizRQWA9iYdJbS6DS3/XVXYWi/8JY5WvBJFB8GDM4xHoSZwIzV6EyBNkYNjdefYze00PFB4FKrdr/n3usRHAgvUaia"
    b"IIN2ssvYvsg6QMroGapXC1rMXhb4PrzG+p5vxnq2nZFh8+L3/s/NCBPhUFPi4yj+eWl32vCSY5p6lvlp06N940lvHW1FVOXImqZiCYmC72GML06p"
    b"yCoPT73VQ+9O8ZbJR50Eh5zj7pgbzto5aWIxClFoMZWCowO5v681LIfxE1jbv9JFqVPUlaL8hdfe+LjdIVy0v6AWFDJuy1SC+UzLrZkKsVq4cIuP"
    b"oqV2jfKrQtj6M3hYP+ufVqzzQvN/VE7GCHzYvSACb6wFJTvcB0a6JXK/WlaJ6oJIemRUGetZEt4Ni9ekQq3HX/mTKTWQ2Gka36Off2ZixNkbSFY+"
    b"6yRQXOqIzDzJg4x39JcgBPxGkYNa6ni93EgXiaB3ftvcV9TmgL9geklVBzKXIog+k81uXTIKlIuPaAIMNgu2HIptIW7cmvBJXqMdgVmcb0PJGwsV"
    b"wn4fyQrXQ8KzKXPSpyqCxCpexR7LRt75SUNIYPlTTOw74W6l4zYqmqC+dxjDkrNCXiMkZrstrpaP404tKFkELDeqHnVq2lVgH3xe0HueL79FLaRf"
    b"+GgzT3myARKidejsg6M5SoDl9jH3WuPiXko1HaSMnf0a7RSUy/g7sq6UYnqDZe26G+KLStGngjjT3QSZyEm4JXtNecJcRvCX5qZG/WZFcfNK/Pm7"
    b"B6fWeICQNDBAnVrna4jjJ7tAuB6JCkL9WD0QbVfkYNxkuwh8z0LescHKlTk+dNuxGUglOn0xGoLLAiizUn1YpUxuWL1EPEiMsZDTxdXXWy3BrIif"
    b"UH4De2Z/t29BLp+kA3VjRVKsIJn0lwRB8DfgPKNRe+O+hfb5mRQs1o8iR/IVPPamygo+golIqDsWfn2CYGZuDV97MQURL7WEDH7d6aPqx263X0DA"
    b"0r0ocQQlnlp1ws/MC8OZF5/vKLOVn/NiOwS7Fnkk9bXysggvLuqlb0zHWeXKE+/C3JamuvOFWFU0wr2bCGpdet/a5rhJn5Ls9nLCTltnW5k+tmhk"
    b"7pjFP81x2Vj826MrJU/hYC/zaKndJOBA2SIC+SzICg8hubhrwZE3XPoTRLJO5o2+3gEW/l14DmLnJUm62jRlDBdsdHzV/GHlj+YAeO+kUlyrY+oz"
    b"KYWd90NlmjR+zGZHcuka51moh73gCmc2OezGP9qnZM04OEU9gj/dQE5UvX1+ZNrHaLOZ/MdoNogVsVN3Mz1SdU0btfMTS65PZT/hRxVL5UY9K0Ot"
    b"LFP6XrCA/h6AsCESVe1w6bJaEOZVJ2A/OVk5M+E3uIfmFzOGnl0lIbGEUGcnKoGnlRjUWfzcIaSgIKvU4zhOvMfcv8eF2U/phxU9GSDtI1oYvZPa"
    b"T8j+sFu2FAfdH+nWuVVK+e5ONQ6vIYaWhHkPXXT1foOaoGmUW5qDHVh8n6IZUVZxvjaFJWpqLZklV/r8UrVHIEwUf8AZ0CFnvjZ7vN2Ax28awZnQ"
    b"EXU8Stkx314V8NPSl5pUaha9Cw0fKkLk6zCfFU4Z1/kqkBhWQcq63McIhilg0iDz9xnt5YYY0vok/bFcLJFLb3+566A3gjsBpIvAVdEzfvI0oe9E"
    b"PVufejXTkEvmrCyOFOM5sRR1vt0l0MiZrUvnZi2RLO514LzaSjNKU9kz5+z7mtAY+rIhqKgAdv6tCu23HDNXyUxLDddNQG9EO6B4lqWzFSaz0OGu"
    b"DWU0Sb27TrY6373YqY1Ldkc8y1UOFPdJm/kbxHSduh/8KeVVWMRCYaPFWOEps1HCfv0VYZ0MN/6dnQX3SwXoJ+BVZATmTVrLn97q8G6ZpggKr5af"
    b"GUsmfsACe1zxtNMDYY62+Ok/NLAQM2x5DkawXtLFF5PE7q6SI5yqo9Ua0g4wl4ctpyoWzGs11RoR7IdahU6NH35lGIc8+dPn65vvviuF23kIGDtV"
    b"+5OqxIxySJDDrDfkK6/UAlerzn2FXcIg+xivO8gn8KMWCLf0u80iqs1zpDF2cQM9whrI8aq0utjZsigcywibL+Qte9miSa3TQwb98KzjD/Ds/T5A"
    b"pubOcE79XdsWVWd5m2v30RS5F/WDmDTv124uKcfZhZAwk4JA5cWsbAx0YMQz8kZQv0wmX91DSdM6KBWpP9JP5LGLvvNi/gURxlM+NYpu/gUR7UY5"
    b"Om5lRFtI0YonNC/o4OipHOzmH5MR9WFxWrQQnAJXw4q60VbxxvXLzQ+6gkamwHBEs4A2JImCXoXWtvmnk61z4RGZYKAbaT3A2xHd9OLPGY0ZAX8w"
    b"iRHxJkeIkrXNTZd2Qd1b93gdT1N9kl+vuN9AdOMQheWO0YAarR5koQlOWKlrT+Y1YTetEEVsp6xQafwzlVn5fNaHcTdVaHoMbrUWKjFBV4fDTgpu"
    b"WexO8jMYis1RLdi/W1W0E7u4yrZyIAxoyMF94kVgho1PQb9yKmMoTdrIiqzhi8qW69G8yuHlC8oOP1zlb51F1BWD22kEx3UWf7g7tboARVYb0AIZ"
    b"UFcJSnWVmmQTuSpsG7Uk4gE/hd7SUHAC/637/s4+G3I9T6vqNB/6QSwqkU0kzwunxvZomkCqJWUtGRpjm3CtxdWQCu18g/F52Ah14FNKpV+sfxRN"
    b"Un7XQd2ebxUu/btj7ycHpzodU7rm46iKWIRwGY2x9I62FCMTgDwymG2Qlvw9bh0svhdAme6HULsAseqGK7ETeKxRo+dTaTDh/cU/rPMbCl7V7liY"
    b"t6JuJRZVc1Xed/5LjMhh7+ATfMI3ttpzpr+LxydKQl3+BCK2ylR6vBQygxc+FBSYgEpBVmuiNm7hii9t4/0V/R0HZES5r8AR8fmxyvbFH8Ew3plr"
    b"35lnw0L/pMk34twvrO48lJQBThi9ki8+F5tHEF0l9aNe/Vy11YzSHih+RrxE5FVLDvZrDNHjVl9ofgz9ZMPWsBCvC2jpYAaV5/VuPNktslEIceeT"
    b"w1Z4sPUuCw89JNz1i94hsx+hwTAHzNKpA/A7zC3YwkxKoQynK4j+ArNjRRwDWG7yFV5qibPNSbE06lje45Cf8pO7S+gBzzc+U89nxxJYF/CIDLF2"
    b"DGSAYWjSjt3t0u/O+9hTC49MWOUkld8NfIUxJJUjbEeK/rLXHcUBkQQnGeSsQ93DE36J3wGxAXVPu7k2sRh+WfdkXjvDid60u2qlf39C3hhggJMe"
    b"cGVv6XaYuvY85Vxki/o1JmfHptHovN8yy2XKS8qMBHWFUyxeaIljKphXrO6Dbz6DWxazANm/4/Wb+hRGZD7aH4BFPpQM2mkhl/x0+bopwQUgyL1x"
    b"euwJt0gpqYZvryerWkCtUrGShhpz00R2X3cXxvn1467humSYsuqUrXWUUMYqzLT9MrPseshy/JoDXcrJDRpTHdvUFqWouhhTHHF23Za76iishJcR"
    b"obCT1WG9apcot9TumySB5evfbu5RHrZv1aY9iU8PVfHOiUeiAa86F3xFyLAt6HPphC6EH9QOYYseuDux4LYxxcuHNsW3qd7mutdWhTJXdkpB4a9/"
    b"R+nVOvueRSH4sR06qJyt1W1A6DhDJubGSvgzmYT+LCqnQ5rAxH9i7V/W03gCMkcfh8QkuZpMxA8aI2YXWm8/uR2V1qIBW8FVXcZcOdVFL39e9fAC"
    b"nbNwlSEhXxHhLZfbFReyomXM2IMYI088fz2M2ghQthxLZPDpHYIvf/t3oFff70wdL86lmOJqYE5ac+MnC/lJsXB1R+TTK25EkGW6DsJx3LEBRe2M"
    b"hwUtEpAN1sEyJ3Kde7zXiuDjK2Ft504HBB9CsZqfhnRplx2Xp+QpubDA0lPM/FUpgXMfejPiUN0VHzhcJ48ITtfB83WhTOrcoYaeL4Ymb0qhOWxi"
    b"LIPoXpbAXSFvdaRm1K6m+IDpfa514eezgAlETqeCL0UB206foQudB3EL8NEX3S6sYTk9C4pe0fVcSOGyg19SNfLE0vGQ5d3g9yGxF284O1S42czN"
    b"tEbwXKUkya2dZQbHlrK/NpybpO4OgkTQwM0XmGl3fzdh0RY98ha7VSiAMnqSF/VycbrD4IDEehhjc+UGNEuwUh5E1ycqGMVDNpMDcdZ+oHWp7Nbl"
    b"h/KsoHA78RV8AcZxZZRMsIGU4ARBIn1BCJnQnakbPZYp7WrJxBh8450b5i5Aa0X70H1M5R59fOEI4qaEeT7Mygg962HFPSDE06XaultbPRJo/E/K"
    b"M95eKxbBaJ/jK+OR0nXZd2PXYPzSeDToCuhIigeQ5/EQVlYDWm3Hql181QPlMRSxCJ2jtKjHbHFlecrTCkyzY0Lork+dODtPfmvmw/MS7kvykNnr"
    b"x5KdXxKd1mUMYGpDp37vLGESKmd4fun/8kH5IB1CVhT4IRYQ1u7u/lgpA1S/By8VbJ8KztS8saTOCExMPtY7QeuI8KVA5kB7SiH0B4OsHwbWOCN8"
    b"X7qcQtKcluzJrhKwNNtohddI9tyk10CHxSHoO9RZU7rFGwn1PDKodNU55QA9/90/FmWa/ual66DxfflymiZF33oCFZqpbcNaBzBMn1V9QGkGwScC"
    b"t1BJhZ+oFXUDDjW402UHNY66EHvjqr7kjjqHIB2v8p6NSOkmjYLFzuRvDQF/7JPbg+TVxl3xEeNlLV+v4XBZv3/R+tFfjuN/zQeq4rU9AuWteiv7"
    b"tQAhIPVDObEZs3NBUGev0T/VlTAgffJCMMZQ2ncVDy0rl4D4qyA8G1p+ycsPXjwVf5TPle60Z9osomEGmRYhO7sLUvrC0nlUCneec2+eyL1f2Q/+"
    b"9GAnZ3NPXjhnzaDHSxpkg9+czArErEfkXlTGQuStlM1v2E45XIo5TQo6/mEHszhKVqptyJXZw9GUGlmwIE/WcfzmjmBCK1dvGukUu8ZqKobZGNzc"
    b"1ae0axt+4JpG6R7g0ZDZeKZtfofhJL1EcxhCL1BBMo93HcD5UrwWe5NAvpFrYiRqPYQif7TY8d8RsnTuC8wVnEjMvHETeWGZYY5rWm1fbqQRcT9h"
    b"Ic0igLJt7MneHxirvrB6ZEdOkfsIZ3DKWNIpZQPMWL2ahXKKawYQqIKu3zv72qpTwM9PX8cVliPHe0525xJzuD6/m5MK78uPXDaYCCK5uqkRZ6fp"
    b"clS9BTdFwOnGL0DtZzX98lv5dzYvmj4z3FDmV/z2P+n7m5w+yHn29ZOCkvyC03mo0nqPh5dmyCeilu8IXMKBTxZDMCmI/UfzObQXrVmehYXGQxtK"
    b"uQSemWI/HRyjVF3Fwrse/UV3kiUU3efWqNRP4kiTHmWqLo1WE67fvmsDB9ORM4l92kqXOx9b1vcuXa5llC5gk8XMh84hP6Qifbl0mg5zZZmYHX9o"
    b"3BpEWsP36h7RqPsB8cVhwn8c+ksay1FeRKSLZVhCn/vJdL80H0CPUENAUSxMq3nxrNWAXwiVzUz76dFycIMAhV5S9X3OIvUvfJrgYbxEnMx6bSG6"
    b"Jrl1uWEocu+3kJUoDuWV1hKRAym9WJ6EafEvgFcnHlFspLpvpmtyBlPIJys1U6DJz3a0tslxJNt1X3X6jZyMQslPFRSAvWVvjFhjs4tr4RdJOFFy"
    b"DVR8N3lnitSpngMaWPnzQzOMosN1p3xGWXStLzCUP6cCaZwibktQhVOTU0EepAcDSiJIeLHCsxFfMaNmePvD4zT4sXgIOgsQKFxUYGuBBj6gT5mV"
    b"/upgIqW0LINcsUMWw80fpjI/fwsirTXYUT+2/1E8oG797lCBHXXefJ89cmX5VgSGF+jjrE8pwQ+GFx3TaaKjbfot+dZUCG31BiGOH0bLweSOKdOY"
    b"f4tHejwizK/UcFCSuhd+WLIiHuWcdmG7WfzZsdnfgvRItznX7TbtcMAJ7XinGaJ9nNxPbryfS+YAkZVX8gham9OIJvfHnd3GAcXkzz/usNyXiEK/"
    b"vRU+I0dnPJuUs9me6nJ70hqSPTRee5pAoeAZZX2RorTlaBc0oaEeRJEOylzPI9NFV2tk4o9Ahyz46kW6J4M4FBNBv/jo+dxz7B4yCJFcyYULxW9k"
    b"ti0PGKJJ+/jQC5J/6QirftXxEewp3Upq0cW3sLurGCi/r9jgoBCTn+L71fHRFPBGR1aZVWh1oIThpTYR0vLnUv2YXmjREvU+EXk64ItnccvcyA7m"
    b"xjcmfENFL3t0K/hhTnyWCAfvG86bpL3UDpGn7l5Xro5XwT6TW1Oa/YBmfpSFvhmXFU3eVmvj7D9mllrSjcpELOzK639wkufGb7btUTRFbf+l3ulv"
    b"OPPsSN9g3ZWFu63kGYwvyqlRRFGVUnxGIkyYov486sGcU5cj6tHiKZzORzT87n0u00Gwti7iZnqZBVFVg/A+F2zhlhFtdtQbxcwxxq3UtF+PxXOs"
    b"Rre4owx9MNERsVFPdx/Yiy2WtjouaT9KtPbBcyIRR+/SgujAMXHzDHgqujyzXVlZH11LagSbJmuHHokdnRd+VHg+rC5LRgSxD6Axojw/M90PdpA8"
    b"+zrliAqMeUCvI7qGGK/BIZiBKiqspHEOwsKPXTVCmpzdqEQbcPOIyiLXXVszheUQMiJ3jPSXSbbGRtF2+nBqc5JQgfZ4Kre2hgwimzUZzvqW1Eqr"
    b"2igzDCKHSPohJj2ltQL9JEVcCJrlawzDbYLAyZs2rNHGAcoc7z8CRA8TuOCim9ahl5pyRCqM9S7+YPDLONjqSg+WpAiXO4x3pstpvTUjkwFXsyvU"
    b"+1v0n30cSxHdD13jIPFDVhZtnHmtsZsdi1bth4Uq5bR5s0KUf5OGYETCriPpjTW8GIIa29NTI7ofP8+v+OaeEMaPifp1+0BKmSmxygi5PTTbon78"
    b"ZG59SBN+xRUO+UdFAQ+myryDJ3v4KYvySd2I0wdpi3vz66caETctYrmsVV8USTJ6dWGIh58jaMLVs6fIQL6iORGxkWpUJEc6Gm1KBy4hqhBtTwQD"
    b"13taJf2M9R4/6y250zVE+wAVuUkPWBl4FFwiKLHXAb6CMV9Qkt0PZrTS6xqFK2kWHCeND+c5Kw1kezrTGAUeel7u8PSAnEbV1XJkZDuY5YnAwcL1"
    b"tCjrQcj7jQ01/twCMrrKDwGcZwWlOwysxSC+TrhbptOqCrdg6zUhnF11C0/fakQtbks3WzH5jFlrBIEq7ofwWxHICUXM+CXDHeE3nnxjFJSCeHpL"
    b"Vwb0vohQm4agPn/Mm53aRpBOhbB8QxCfHJ9KTcthr6Kxu7ew96ikXmbyWZBxJjqXds4Tqlk42lDUPV5yLMvf7KAbfNDoB3/J7FXOqPkmoIKSLlu6"
    b"Qz3g052DzTeOckKiSSviLTDGYHwpwT5GCgZZoSbvcW7bq7k96lJdq1jxCavyFOT8ZXRhOl11aC2ILXPgtoQbPDQO6FzK1XHIk2e4Ykm/jzVWt+GP"
    b"Yje/zvrKZt4uHeJg9+4WAL+yYAvfxTYmpO8kJ7JM/DbLOLmlxMeptULiinMbvm7Ptvrr+4aQ7zjCyVz+gFxBb9nJLeiLzzK5UKYWQfpWCxxxGXUX"
    b"owc36G/pN4eZnsVw726H6wKzS8mJ45u2MEUuu7uCyNkp0MdsQaWlah0NQ+AZSTScGawz7AwpMy3pFzwQKIKuz9ikHN3zU6CdxAaicWDmEHg1cIVe"
    b"LUPa1xg8GyP00cduURA5abBtFpjYXf0HGWSmuijhyFfHsktTyLTKdb2emmyM3JEUnEv9G7pz1KV1nqf0MyyFE1cuhoIH0EvlFBuSNQhJRXd4SMNE"
    b"Az+o0EiyoaBjTiYJ4M94NXuTghQ1/lmNGR+ggwYIT5tmr60PHr8Owocv44zmOG6YnmUl8adIpuArUXafFgaoL/3UmWirXLbAaV7BOD3clffP/X1p"
    b"bXEDLokcPuxUgSeGW1iXJc7mwSfXo3pydCREA4oMQXNCTjP15ZdPgTu/UQwvk1eQF84e8+GgbU2dVZ/YA3y2Id9lcV8Qt3dkUlD35tfdjep3+be+"
    b"pW0KU2JSE/71N24W520lY/ldzKqdtYl2C3rSV0hVY/w4vpwnfUkQIKZDdUWu1PHv6BBs8EDrx8O5n6yhN3s8WMBOh19y2VWU9tVm2awgNcslJNw1"
    b"Jk+r2cwrGVYU1tczX5v3XHZxVtcF9OM7ZI11lXFbjBjAEFeH55LqcJ0mUPLTNueD25liMgEYVdEr8+F5AVR4iikcLQr5C66ZT51b5V4YoXjk3BLj"
    b"udWaquwGKMT74+5fSXLumLwi9QOsj2OloSuJRdsa8w8hCJOTzub11ejAMITgwNBpst9u+SnD88RPmUyoxm8UB+M2RBTvnMQQPjJxrLxbsv4sDO0D"
    b"jiI9r61BVQKfR+N7Xq58tFFrCPUHyWbKrRmM4OJWbH/rT96jwoQYYBgkYxWwR9jr4/NTu+q59cUpTBP/KAb/dEX8V/tau8mrfZafBobjtzYR5AfD"
    b"zJJp/5Y96IpKcxsoqjBt+RTiI5mEK24WrdiAhIRW3sz9ieDz8ZNffG05d/fIqT4Psm+yxeEDvU1zrRTfCmysiR/+XfsWqTZVEshG+/VsGkTsdqE2"
    b"oeGr90NJmED0+Tu9v+JkQExWv+vx9QbMNhcKjsVDsEEsHFArepR53rs49IXj44Yft2zF3tv5aaLc89VKTP/85hSBOzG7IpxecrYBkvGN4XDeX7wz"
    b"Vf0XqadKFVSwVp2qicHqqBC+a2AapWPzozKPTIP0mFQKXidTJzCtMgrK/ULOXtUl4E6NBwFu411icDUarIV/lyNo1ZSY69fH5un+VR5he0PS54A0"
    b"D8aq6+EhnwhRTqNUyffaK4sGd69J3wqidPefMx5a4ToLm84KLFZzihtCDLefMwiOWvdBnY1+BANzh0SAziNlDZuuotoerH1mZ3eFqiK6F+NfS4B1"
    b"ocXjrCBtsln3UBcbwm+b5GNgPDd8SxNDJTs1EIxAXzizgmi9MQ6j+Pe52YK9iRbDMOzGKK9XCWsmu/ifhjIBbNS0uQ0Wd4rD10BpIB9+kSViwjiF"
    b"2pYGETJedsM8NoXZ6v7W3E9CR7dQKJbtJyo5CGGAic83FFhE9tuUmM/tG4E5TBNhCmr5UuzbsvSIn30HKcFk7onroGmLbw9Hfhb0KxrpUV3FpvOJ"
    b"C55V5TiFUfNlEmrbxcg8ABPY8VBifLiY4vpsnE0d3o6hCos3ciUmeAxhXaRmLv+pBiTTceZ8M7wOMrie6JgG3Z8IUVsFzZSUHfcQCiXwrNW62Dnl"
    b"jDnVz7syu1Y4TPrWG8QWPp8k1W89zd+e4++486Uyf/ESJAiUOzdgSgwsAd7wnwHuQ91+gYGPwfD8ggu1gChiySQpUw+9BPr1hpv53//7P//nf1Sv"
    b"V0z3//Gf11RVyH/+z/8+xjafivK/1nSsy3/5APQ+/guCRPF/vdswCv/T4Mh/vU/o3zbCsv/1PnH/bHPEPw3P/Lv5ZycKYf9uqLdB/npDIEL8Z5v5"
    b"ewMCI8g/DQ3/u/nrFnn3/rvB30YU/vl4URT5/+f/+r+radz/q0rz8v/8f1tD29//+k+X/Q9l3Mv1P//7n93bfvflv8a/o+v/vecq27rZ/wVD0H/Q"
    b"EPTvfUW7zX16/2u70vm/tzX/17H2/+M/X5JL//X3OvhPVP47e+GMwP5XAdHSS8zsX+wYoaMY1v9ns6H+vv+K7xPz//eQJpuVSHWSFcW2oCa0A423"
    b"PdoMOtGN6qS2YNO3A5f12nxgFFXQkcvhmFWQ9M7kMAVieH7jGQFhWptvJFtQmFDS61Kzr0uWcBVkQyuq6Y2dQGOO+tq/8pStpVRwWk34xhaTikQE"
    b"yhTpHc4SmBv2d7amQSdpjQlkIqoXCp+284NzPkaR56E9UVSGhYqPkO2x6PUXkDaQJyq/vyUr/pbEOyNR+fACLEtC35qxreapS0qauP8aVw9QoJ1A"
    b"8Rz7a9nBKAEG0n6l+lKhEqoxXElIeSlIUjGGrjaRbuBS3mSsTy1BVlt5m+BzksshI/kBeYhMiOrXTFvYfgVdnCaUY6YcFX5iI0ZM+PoD6tzAcul+"
    b"9BSCUGabwwag1Pd6QWbYOd3VQO9QpzbhOp50RS0U3JbMMw4RmvO4ZWEJO5zIVEB4FBZ1voprbxPtyA6JoDCol+R3tnNODV/nK11K7t0tyvhjd76G"
    b"j1YVwE4KEDPrYiMEVrQZ3xdl9ox+uswakbCh/DdkRZV9ggvKij1O+52EID0z5zRAVl4JM3hNwhg8zRPgf59vhoTMDuprkLq8BICks5Ss1YXqOwss"
    b"mffRsscR8kmBQHGUhU8004Eo8PcjydsCmZPOcHeaua6YpeDnHw10oknP1uVNHTj4CUjlfPqO2FS4ss0ZR1gdYMxveiR6lEiwPDJyFfWY+kQx2r3Y"
    b"FjkFjs+CtH8QVO3DdbhilxVIKNKHEqhs5KlSsPcpmbBC9qpnMAprK6UYxNeCyX/slWK+e0ht8jYi1wvhZWUx+4hYduQoOMcGLOuzFbIxYBPEWpYw"
    b"RD0tjfN53HkBruk7i/DLzyBJD1WWHGi0eOvGJesyWIFKM66sM1L/OuwVE+/8NBeQn1XeT24jT7wztwNTf0CKHqOOQ1d2CyUF+uYiiBWh2t9guMLT"
    b"EFRrUFUXCpcO+z1AH7NH3rfo0iGKveN97HRbNLJbrPlxcne9bz/axOdQ4SlJn9WyxuosV4Wtl/SZhgaiTKMhIjcGo1/FoZalSkd0jykufrh5+UHR"
    b"TnCumKEY8hL96eCaiv1BpeKyrOt3bloI7uApbs79rQRfeort2IsjNbPgzYTDdt61LdoiauIiSvwifuTU5JTUTI3cYurKmmwbi52J0pTQPhQ1kIWs"
    b"PZSBbVrUW/6WX1Zkf1LqmlHrvpFtLqsZ8cNwPiOykNBc+nAS1qKB0pYbCtstnjT/AAKJXcD0gM065iqNz+6ei3P4fyk6b+0IYSiIfhAFLJmSJecc"
    b"O3LOaeHrjSsXPmaF9N7MHS9IauKdc07uc/ssRqMiWohnW0cdrvjRUvK3PMZAjxxdwV+BZgmPjyv5qUofWUBeRYGzNWoj5eDEJXtD8IjUreUBE8pb"
    b"gz0wDUEFPDksBg0KKcYkMIydsAfMiH/4R1JvOkCTE+WjLIPP9Ucl57qYwexG9oC35cGCQfm74SkE3tijAkshnx9W9IxqllhoUmYt6eMlDOaIYVay"
    b"90Xey3zsZ428n/mQ+wabO2rNU6fBF5UFLqF68M2yT0NFpe3CBkNGXbkhbzgBjtQT6ymquyLPsEmk3U+DZvQiyHSlXoZxWakPbeZSkYhfx3a+Tk7Y"
    b"sfHHszfGniBLptnvlr+ZkQk7IQkRcnJYjuc+KHVgPHnaxgRJpvR1lOGrqEJM2M3FGV/5oDg7+X54yps8nWR4XULB6fC51Pa5sM2f4uZpeH+TeCFQ"
    b"jWebBvlpr/QL4gzemo9QauGZ63k5BP2tK7jiJuy6O/PpCqulsWnJ8i84sfz/vyBrF0be9SbSrz+ytzH5RlZJaFtfblsn4sUJUZA14c1Ud2O60zUd"
    b"wye3f3stLQ0sW+ZsUW+XvJUqT3ypgE0p+2HVgc/4taFNpqiR3Jigb/d7+jkKJnkEqtCR8bt7TkiYghFTLD4Z1U2t6tJJOY9krx/WzS4g1AZYha19"
    b"DEofZK5hmnmBHf8eIvWkdQHoUbCUpu2sZ1kHA2i9/gxkFkIbVYKg+zAqWErfjBRTP/id3x7o5eFDARoNP8wHblgQAy/9fJc+PepYqwiL7uF7KCof"
    b"Dm9xf9RQo+uDj5EYnbSn81x1E+SUZraKNuwKN67pg9u3/+pWjOdKGEe1JaLCfS/HnaTa/bjbHavKMX0cbH+8pPsv8EmGCB037x5zPa/vSFHlLqqa"
    b"/QZ+oon0um2UZ5WrO2optp+eBjN2X3t6f2Ui8ExX8IXKuZdGuC4bXO27Szi1tmvFsyaIJO8aLT+UjpC8PVyGdYaBbrmbRyxg7bIFKUe4pMSVL2GY"
    b"11eMGvYmuXNI6dZTwuhmInc3g/hbTdCd/zMju4Xt75ZE3KmpMdCtdW72rUvju+mAgr7J3DqvTn9o+noreV2Y9WG5BRIWSC7H80+Km1LZiLmflc4V"
    b"C03cOzfneLlYGAoLbUyg+48jupMf0und2f7K1yJ6QKoGc/4sTuOi21/Izkg6RBvVhWzNWpftAPdfVq1KU36I58NLDl5w4dzfvDPFgtxHftLbO+Ka"
    b"SPZ87yjssUUo556iPWmDw3CF8FbvYKWxtEIbXHly9AEIa1s/CeSQjahmInSQHK/uO71n3ZWb7cko4aEzxqq/S2QEa6iWKlZHU3EK3s5XHP6Fgb6e"
    b"Quj0O+ZITTwZ/7/F7A/ARfcJPzuA5vDKLGPYRrkZlQYRYtepRnWOEjLNpbzG9B7qXosONmN3hRcK1OtcVaSPmhKGNazgFHDoMfYpKVWbfjQJWb8o"
    b"sVBeqX3hXiShmoKqU2ZALQIZF/dO7FlRiLDgFvY9sy5bpLyZDts8q1OKeOhRc+aLgPq+4aIK1tE9n2k5xRCJQzImfbumxE0cJrInHrtdYwTb3+rL"
    b"u8DB5y4BHRzUaDwTHEy92XrOfWhxIYl5xNswOl29yxVByepZsdxUSPG4bZbCXaBxQ+8lKgNB6Hxocdf8jJ/YIADpOR4RUxoR8IAw+z8mbVKRGZKf"
    b"fcdJOLRK1ha5Or2ON0R9tAdyTPHXOPoyLPdb1Sa0tOdCitb9OMJHV47u7W8caT274L3IL5Z2x7ZMhRHKL9yoGk2jeHbml7MoMkuIjUflR2QGFydt"
    b"Y/DT3xl4lCedIyv/Uk511AjUxJvE4YrCd+/n8E4hYjUbptwFg2gMZh5YfbWNI9EP6xkOrvU8912FX2uIP1gH4/MjHMrMEuFh2YcLFswQExzyPbEG"
    b"2F9j+ELLKiH7pNh5Opx1wQTnPDzQA6q8mAVfzRwPnJJ/wPK/P6gaOj2iEar54ZXycyMgR1avzhvfdS/SagLwfSRGTYCWvre/p5F/DLhfpaJ+YKrE"
    b"+QJo1vcSH7smRaYFfhuCqyKAHYDiAmr/fIBdbnaY/G5YU4lUUhBgc8L1W0vA/s4B8A0YAurNk4RV/8TpZoLRr0ExX0a4ppqWX/kXBNmmN2+mH/0b"
    b"z9usWeCzWbQ6/4rXwaONDcmAtVJeZ3uJ+H5Ez5sFXfS+mjqpnPw5NammNKFm2//ddq9tzg/aqoGUlsa4ZtAn0mQipb2yMr7utL1/rI/at1INXtiu"
    b"wJbmwH9FpbE2kpWZ5wq0Nh8lMZIkFtZWDCJo3SZ6KUJFQvfTiN7nn2zYO25Ev4r+QekNTT/0dF+eFr+sIl0nLuQKo5Jl+UWsbX4QsaSF9v65Eq81"
    b"OoK5EgdV6u0Z48Ao/ur7ymzBIEULlcp/PYyOg0ZDtU6coCf1GWdylDLWiWKy5HjUJPabSLW5b0e3Q1VNfQTXZCVrOq7W0SxP8FyyZbMq6roQZnxu"
    b"bXynUl5enki6H7wsOGT120HfgJwmwZ/biYjz57CewpSE/6Mn7/UO5augNZ+xsM7dP6HXW94hLVup3ZpnJJAaCJGdM0td9COkbNt9nehXKD4pAZFn"
    b"mUM1NFEKBX8Ln1s2/vDLAF32pY+psxdO/4Dw3FidmEyaRml7H20nPRHzmWIDO0xwmtstk4DvslU54b3ZjI6R6L6ER5JQb+h98lt/bwfbOobo1uQT"
    b"SCh+hNYV3Qi76Zy+Eq7R8rU6rq9jQ7qW0ziS5XpRfja7/vQiVUdsXZKtqWLno8jPrF5Ikcwi/nydizJgn4QOdWtBELX3+H/7Za+9mMc3aW2OZ0U0"
    b"B7Qpm2bu7QVjOh+iLRJYQGjbYCLgbpzXnM9O3zwhaA5PBUVPlBzhdLFqNylkVGDt/Z+unnySpVK9Hv4sX05EJekz8ZE9X3c9FZ3V2ikpsk3gFWUO"
    b"JtnPhwz1jmJmK9V7VAwIONUbf1m6qawZTwbfP9GSwZGetVvj0d1xLL2El52aU0EkIspIHrKl0C+rUGrs98XyX4f+8L3zB+nCvT3YgdHbVoOFKYWP"
    b"8T1VnsBETlH3aRw1uIwcEB0TvKC4OLm0h3wcR2KFnMgN7nhJxOxS8xFlb1fgkQ0cjfPL2DG+8ZNV0fRWsdr3UwVTpc5dRiRKxvwm/htmtjKXfl9O"
    b"n4Luwojk65WuX5bT7UJCtsTxjLQUQSIH15F9UuEZrVeKUBVS6gX4DlTZHHVnILQKrQlDcshlWqbWTiaU+Tr1BrbMGrvKZJSLu2jGSpxuTqccmXdo"
    b"wrd1nseIQBAVVEEfNnygWCm01I9vxlOfiWyZCS7sXyzuwUoO6coS+v7aGdmzAyf2XKK9NSTQUBo9kBH8snh6rjCksrT/AYgY3fGmQj3FkUVLtKKA"
    b"vw2A7YvbsEEyrOzPJXhA8qnHe8CC8C8Yqq8gJJjn023dE5E4ymTao+dfl5uQVRxJRJB5PBFWSLL/d3cDW7XfEgstDeJzkgdf5QDSQuLBRmQbjuPB"
    b"pemlQpTDrr+iGb4g6m9HPiZtVFQp5oKesdndSA0mxpi0/hhAq1Q5KGJh9WZXyYuC7+8D4NTR9fOFGH3WfhkrxQjUtOnhflEGXPnGm0nauLb8lxOE"
    b"NwrcAVJ6JwQE9wa+2NTM0HURMZ2r7/LDANvblGAa5SQQn27l73fNJhfRKX74OvbHYRoFaGPgA/BE5c53yxsjrAY3HHRwCMdzuUgGchGINQ36kkOd"
    b"WpVlQI0K6gjGFxJM9XYQpGekGfVQDszlW00aAW8hEAe/SJuC3/YuJDYcRFOFUcJB7Jjc0myPclwhQP6XX4MUGL3kqu1BVr3UsB2qKAy0G86gE2/O"
    b"C1gXW55IhGNm7woszQsPrt+sgRmQgoQPBoMvTrvJ0fB5XNkzEn+sKr7TVlqg06XE1xs5RG+qIuVvPZZ7gEIUc9C/O6wzHpdwWR2Lp6dSlpXMRAi+"
    b"I2m+ogV3t75/5pgG988QGzhzmlf4Oap0aZVp8k94lmcZ5jBcsQfKE2VyOOh7GVC6ccoZC4tK7V0Jtd/waJcY8Hq1zvrtFX91BCjlSr4rvDPz5//J"
    b"RFHRcwtauP7NWlqkx0Mz29bK1oatxGL8/NpJ83xuir8kR5+TUV+oxwGyhZclQPtm96UX6ctNErJIVLP13aGnE9y2Qto9xtxuJlHVcMNw7SLpUC7s"
    b"AW7ptv1Vo9CePUyRAsYyJfdQWPts2FBly4Zzl8uv80duwp8jRi4DLGsLHNx71/j5ic6P4sR3NSPNUQVzM70RPE5YhfpFvDXgjjW4AmxbkFdBfqab"
    b"bjmP1+GF9GIVnB91ia8CVvANSQaBTLBKxYe8DQ1ewb1ZwV5UE6s+YThBl4+O0+ENpBDBHtWpynozvPqi/WwqxgTQJBHZh+sQD8Wka9k6VNhfHrQh"
    b"ZcR2wZLFnR/zzv/o0Fi+tPymvU/2g9pYrfPYgnlVAM8FsWGX3OsDqL6YhFduFmZkTAzz8NOXEClRbRazh9vcjV2XkQWgkMsuOYWcQuDciyWJAKOB"
    b"pIe7uD3LNsn11q75VUxCJVOJuGwIzF9854iKJ2usBz4a58wVzDfZfu032ioJyDHE1ME6/xhxMcBPKm3+j356OeX8DD2gpeMCKtXeCnX7sdYd7qyt"
    b"bhfdvdyDKtCzEcfnk5j+AZTB49ASbg2K79L7yRj9VuYjhQZYnCvX19zHGyznHQOG/GO9YTcTGtc6MOqw+AzoKJKUsuXxNr/0GGKsPkpoKGP9vw9j"
    b"JtgEa3xTMQvNpVP8Fkh2tuZWmWo6+qzR1sjZXUDxrwiZApGOd1vh7vAVP6amfNC6mzA4xXg70P29336u2ScJERXGlriA5PmpQO37PRHlCc3UOZiL"
    b"GNBKrqW+tt1dSwVKgAocQx2gR4wElAxKX1xAhojnBtGIKIjnIH/QmfWwsnmQGXZ1CHKpLh5PJ09cQ6Yqtfx90tBo3Egp8HEYDlsjKG1VKvADb3tU"
    b"Nc4jH6HdYLdFJMwb8IPZ3BfYDckfixGU0kOJtsz2zs+b/kg7oGStSF7jzKW/r6Qp4lmux8eySN1LsvfCBMcCX3+BUpdmoSZQTCyR6Mkmm9a+YR2z"
    b"qoTVz6WlYtDT+fmaRLqSnkJj8ODnCAK4/B8bMxh07k2PyQkU+Akg7WvFZ7qaYt/IIcC6G6gl7g17GlwU9ab/kEK3coQE6A5IfcNtEweOKk2ZovF1"
    b"H9jbBbix42hfNAyPsZYrDAUUuefC7ML0ppyrrcNFPY+GnxOirJ1OWBGOds/mneZ17S8MdqBvWyYcJG+DzPLXMCTFE189Ge6OmTwqdeyEN2JPqzZj"
    b"qL7N0YBFeIspThkzfKOcjrQ9J4qzq3o4msAqh7iubO4DFwksDRytfI5BFpsQpEAggvpRE+93rBBokVmNaaUc17QA89Wb2bpXjMHozVhDRabvUiFu"
    b"C2O3pDzTyD3Cs4mSoEYPYfJpJRjfzma47Etrj2ZnE2DVj45aNKx2GcRV6ktqLRL9WCQsKQsWeDuVe6GBiv7NKSAmMEiX/Q66o86kuurGLdxA+GUD"
    b"Qqk7vsPmFt275/GlfyieC+0bL04JmoapdTTjwxJDJBWX8W1MqVacCLuL1uboe3qjk+7r26dia9RNOsOTJkDbHqYVv1BNQx7K088mnFV4vQiv4zBe"
    b"ayw7PMHXdvMT/+CTAT0CrmtNIlxiLjM5n6cmcpxJ1M9aSoGGK9CnobLQN/d7nP8iksH8ShzyXz7Bh5Qy551Tsd9cZadMIuQ+0ZtkE6I4Lj6VNdrz"
    b"W7rmRrWmCiP1f6fRsVk1J10xI/P8HOV/sUMin+1Qg4L0O0odiD6fCSwcRf9ksbKjJ1B3QHeiiNKNjzc3PAcCIJyw9HMY1NnZRnADge+I1iUWH6/a"
    b"OYowY5IXk7UqQgXaxM/0/U3bOcRvbL1tAlL/39mCwhCCyhOpybxsm/l2ygpIrxE7ChsjRYD1Wf9DDvTZPyKMaKy5+wAV7km2mhAQf4Lx3tEyiJON"
    b"unftOkfLVLJixZSxY41BW4xi4pVpRGINg6KKRuA6n2hDtZx3FtrYw4THnTPXehBooJjHVpfLM7pchZbqlzIG7hRGFdRvEtEulLu8tLoseodVQTIX"
    b"btP9fMjVXbTTVqEJkK2+Z088AZ1KW2Zd7mtyNkpiz/MGT3e/QpoVMLqm3C81nGW6lObztsmB5mDv7tmFqs8Xaj5OQOgOg6iCw9eAwIEAu4df5TnN"
    b"kcEExyxhjfCYh+efEPfq/Ws5L8KlBIehAsE4me1u5NCEncvTmEjD0i/IuroRnmCB9TJX0d+KOTsF4Rawc+BBDKWPzL3sHyAxdk/JaevMZ+ekHqqw"
    b"6y0Rry3+Y2k01mJgLdGgAVZpUhJP2xN29m96vQdiEN2fWHyPkvmmFoUspbC0yfo0Pcyl1q9ME9mQynuJdfOIOrQcOhKWkuWrVc9qgK6xUWrtL6I4"
    b"jWY0dh92zVic5CVXWNy1L3XOEszTpoa5hwj7PssshbiGeTAEnKOOvUgHcneQuz7dL9y8DSO1BdlqVEtS1Axg9PdYA5y7okqV0cc3BugjjV2cI5/4"
    b"e8COq5KJVy4gBpy+r03PQScAf0mDgOyfgycp3mDvTpBr59PfijMBYuekAkx6RPDVTfSz9cPes6Pvxtu2jv5r5sTNZKhLJu/8tiGswb7I8GeX6xkq"
    b"SohMnr076kA7BF61HtiWFznb6LOLzN/M+ppf/GlckFrijsONN2r8wOJTj36ifyy+bNulz+mFFxr7DZOFgBkR/H3G3JGazVFQEqqnbtDwOz6Hch8s"
    b"gW+N8/AEUAJKnFYZKMEWOdba/F7jo4DtVseHH4WAfp5ezIlEao1lpH4c19yhgPiRVZ3NG/2xP77wWz/TfiVmU5MPVYafl/TaLy5INEazbHkFXVE/"
    b"DRAky/gpf5m16Tq/EabhzbDuG/vOehkMqlgREIg2KvkhPsyo6CCU8e1MMpna1vPsAN7Tpmpq1mCMOrjppT9PPYXf6Sj7J5cqxCLsCF8sCFvP5/91"
    b"8dcTbwhjEXltIZ8PMESgJDoLXqnISjLpf9Dxi4CqflWNr0oCVnf7OqxT+RCOgJRXokSUClN0FmJphsqy5ZQQtc5JysVMfEk+uF3Pp4kbbBE/YiWS"
    b"gHEHNSDSajAyx+9wfs3yiptKGfxsPDw08j8MmwR9et0wRhiC2YEC9tZrfvzJS5SPwqB6fBLjvjBv6ACmYkii4eWRVaGcWfiF12JgFW53EFDeUETc"
    b"UGGFeNep3x+55NWxsix7D0YC2A3RTOK+tHJze9G6JrJdULATUxn6FCcWecea4/va2LD5FpQ40hVeJEcSjIBUsDQTuE5yGj34dT8YyqRNuiwf6BqE"
    b"gVWCblD9GbQtIo7lN/9n7Iq1WPuTecPl9ivlmtOmibkBa5BeUK4rugBmcH1xJItCH0Mzg4SlTdfMAO/nNiAMZj0l3Ctx+6D+OWdgGfIcxZF5a57x"
    b"IhlAOhL1/7D1quAeSAqA/kyLtN6SzvEXWyTsNmNBnEDaKLYEaB4HTsjZbsSickOqnMIE5cTAlFKqfvjuV5dGQIEj0NlrfcnrP3ID1o1EWRsInfiz"
    b"c3AdZaafhs/YFxRk3lV1Fs1H7pGScff5k4ns1CiF42M/KH547wM8l38NDfCupDuJJxSMjwwR9Qji8QDwPYHFINX1FDYNiGje6eQSPVLBVI5Sokmm"
    b"MGiGQF7e1z2h7sj14wMBuUPppKxYhonQABcCXE3MiFKTl2S5rjS7tIn4FGOctidv13doE3/fGHhHSdq2whVHifWdheItLLVPd7wI7hjjITD45rpC"
    b"Pa0gVgzqPAEzEt9f6s+HZUfCWxxEHXlAS/jxlVyfW9Lx/DKiPYxltc1XMjZ/D41ICbm5AV0ssHgrNwIusxD0ucHfwLc6g3eJUhQebPJzsb6Bligd"
    b"p4SXtFCjw5R6a64FqA2wJ8j6mmEQyhYLkjBBUJ9nOqov1PZfKA4m8nkdYv3P5/Jl36H500l1meoYSXo/YuTQJ/gnyoyRjj2xyEkAQ6QnrBp1fE4k"
    b"mxwgRkzmFRS1a3dn03bW5PnYLNm5i9XhLhoiO+nvkInqUlhW1nM2MMUERbu4IwF5nrzEm1SZDMjJfMyv0ttLqHvs2ZZr9qOijHOy2ke6YnEQS11A"
    b"+6zsH6ePIxdCaenp0ZQGDPxDLR9cKikEflTmHCaao21WtsKr0upcBIcYbu30U43vVZYqVEFE3oa/C73CGk/AGkr9X522t1E19T3HAQdx+vog6yhj"
    b"P3nWSvyg5HYCBrnGLCe7zDwsdZKr/a/vqK2pOmNz8ZBL/zbjl17h/dVzJr7bUaCDlviprGye5b674Km5yfTTQzKRP4Pxwx1Al0pGC9h4AdG6eOxt"
    b"NfbnNovSHvCVvCEQmyCRALaEAYmdAes2GBMz+UR9r2PtXXKGA9NDYZWe/I3Rj1hzGq5Tpy9FlMIqltS+vVJHwQZ9HsLJNFSoC1Ry7+1kN6liD22i"
    b"FJ+f1RD6WppwSj5mzbr4xXUFrruDEONHMj+Ka0SLfKfnzd616IGLeVbZ3WDRr0+sXEH0vKCpI4nH3ylkZ77mEgsHz/ZalvfVolZBC5cjX8TvpBza"
    b"K4IMlaPCYAz8KohB9WDhAoNWapPNPpMRkpkywcNgrTSInUg4q5VwemDRhSqmk05yUXUyzv7js7wGns/HWDr1ZbaS4dp5wcdao4JA0FAeokf541F9"
    b"zH20sbO1JCbq1vj9uHUWa9gZaMm4jYJpWK4hPp+C+sDYGiv55bJ4D6hhqAgiCSHS3cTFjOE4hfQ0WhZIWn9U1W9x7lc46l2ZxaB8x0mlkQr/WeL3"
    b"6yqF6MVIqyLZk2ieKhpJT4SIuZV9Ov4/IRxwJ3PGsAIjENQKptuct5LH8AcEdxB02UJ0r4Nm7HZnM/ze9wLh4F6NDeLg9/+zncLzQcZI1Z5u6eYx"
    b"wkRvioUHJXa+vVBQII7FFRJyL1sqz55fng5oVHMAq+1PQYDilvttXanf1eMVqnCZtrblCDeQ00fSSE5PKBQ66Ueh7Yc63K7vNxwC24HOemtHQO5e"
    b"prNFkwe44sfEYQNF+CNeVqmOmQ/p4OLAeH6Zm68ZKGH+Y4txMb+GA6oWmvlfIELkeSZISojBLFPpqI9iY1LOzOht4O6hDuTrH2SwHSyXzKVz59un"
    b"U5YZNun/Ltk5PP6bJOLPknGLWXJxrhKu3oqejjYceXWABNdTYNH3k3FUol3WtI23YZcmlWxtEXInNM2u7CHXt23oiMAlfqmPys7Kf2QZ9RvF86ek"
    b"NI55D+qTaHPD+A/1NQtT9Q32+DzpdOuwvOMjngiAP5PCyqUEG3pgBYhSFeJU3fgXQMHVrcYXsAHQPtghKyXXRTjN5Ks1cANVS4FnKflpQUAyoDZD"
    b"/F4banxm8MzS8XkIDRtAyxDTzC6Tl0b8iwFJAEgO8LnU382XgwimI+haYW4aovlUO8FEI+DjMRwiKbZ6C36YubeY48xID+qB4GH4WCRA0faUl/Lb"
    b"X6Dc8wHZDQO/mpeY9MxUJCaKWzykq5FRZnE0xoeRvrcFcaSzYDYrZam+cj86y1ipPMXojQGBs0je3Td9Vzv4wOSbYssxsnDK0nIz7Hx17wizdF2w"
    b"Ol9F8Zo1DXKo3vGEUaqCE3+7IqffVG2FkafQMWuLDsEIL9xrRh1KtWsVok6N3VfgzjzzBR6PGwkH9C2lKnT90bax/PCLHrIL0Mo35ofcECGUkNf9"
    b"LNgAI6RJEXqI2E7V8/D3Au++hKqz5U5uya52e1i0PakNKeLoKBT4zU2Iknwm7LXCJDJfksovXjMXxRRkWHG9KMIKSYhSEpVKNMkJCzAnc+6Q8duT"
    b"68c0aDjw6JnwaI1urwBkVGsxi4Jy02+ZBareVT8cDJvfDLAJ2ti4Ypb9ShPS7ZrV8Zh7Ij2TgyP36teQij/fZ19lQEBIGQolESaa/KJdjQ1Rr4zS"
    b"V9zntb3Da1C4hhbILH+50YLkg6Jnti04tX4JcTn5Ixqra0aroUdkio5R5jVxrGco8EuJOe8KWjlMYr76RfZFsGSs7ihyE+XIzerFDw99F+hLplg8"
    b"+rmasg/QgUztNFcto+DziFauI4mpmwUeMjtdRL1FJhvcQfOm4PAVPUOH+ovr7ZW1qwpTMpYdM81TB+VO0zLqUSPpfzc9WN4uDbxP8QSm3FFCnTe9"
    b"uz6f9vj4jVzez+5/eiD+aQlnQh+viDoTiKIJIANdluXsahIdanAEo8dWLDSiWkpv4d88VQWyBURo1hEJex7q4AkhxN6Ir4x9fi6FIyfjVejCadRd"
    b"zvbJOqVSF/6Mky2PBqOC9mObn7xSENpDuBEzXLiaMSNGj1RMRiJI81wl+UWGvIACzhhdVKY3uLqQxsedHOXqglg50PUQSC/VeenwQNk6F13EoW67"
    b"at2O/x8Vc/HL2SuYkCJeUTFV6tJqdeJE65U7PJkS806lxSS10xdU+pHhfj0IC2b27rzZ/+NNecdOre5sudxCFf3Rttv5mSdVowevsD4ZrigHVuCt"
    b"W4whcC4nYVOMXZ3IJJkUWg5SKwDHRDJzuVW4CMZcTC5ojXEtmRxMWl90LGPW74nApuI3GIqkUfG7RGveTVs0N83tJy0+caEkW8ylw9O8jgezWPLq"
    b"fGXxHQnxameC4mX8uMCJVGPVgXQrEWLbQ5ZtRQE0srM+5pxaB4vOoDCUE4Otss5hFS8Kgl/JhSGwtGEC+yuBHfC0Sp74elxYyVyl3f5Q5tbESA7k"
    b"mYs4TZwcHa3gSREp1cWHaT9aCWX0LOpqK0thG17WCb+hdBeU3lPgo0kiUjuBHxAsreVuQa7DH+gdVmhjrWcoj5YvWFRd44vs1Q6E8FIszBOiNF4u"
    b"VLHKqHlYygf6vHJ0UM8cCGNnFuhLE4xdZvED1Bsp6PRd1tNr2GMKFj9AP93Kbmi07ndvgnJgaDa8etnH1QrNi+WuS6qux2xhzhTIbbhrTuuKLyso"
    b"5oflEVuWzS8I1pBj6bSopgr+l02MNfO1yrbzsFRDtL8ETAtxwjug8ZTL57418yPXC3Jp4quOgk0RmcsaVWks9CxwTz5kgFR+Q4+/oYAbExaGmpvk"
    b"CRxk42JcYYcUfQ5dJIQZGJK67+n8dJqMtQcOsF1x03xEAPeohXM619/ycDLyjpDU8x8x5hnoOyX+mz++rvPOSQUPfL2DtKyBFOC9yTDCS60ZoC/x"
    b"JcSovhZv+02gK18BM9nF5mmSdckoweGM0lxerr3NhosKQm7n/qqFYD0NvMsbQFmF0sBvWp8Ji1jGLz4pNvV0ntVEK+olnfxbZrQA95aXvUo0f3fx"
    b"RKaVrtKNYRRSfueoOT3luRdUqZkXjSgVJdAiPmwyURvvrJYx8zTGxbKFR5mfOH3B/+ezMfa7cO/1WWFg+gnv8QdXtxCOlS0lq5X7TsTXH9qv1YDv"
    b"tCeO2xcbPCjKqalmdQ39PPzw1ovP/bILKuA8waGu0UzCNnaJ8eBZBwTI/RuL1djr2hjNvFP0+qO7c3vYa4a7EL2tnA395975Wjs1NG5EijTYadX5"
    b"5Lyg2zm0LWXI5F7QR34npvQRldLG7yBeS7PgbKfuNZ7J6Tk3iliVm6DpGPMGW+q97mbOk2fldFgZiP6c/DCDhE9XhfJYtpJ4aapaEJNduKMpwUdD"
    b"lm6yWv5L32h9OYu7EQ6TW3ArNdDnNXvou0KY/3/SL8KKs0y8ldaUw1x57RbUeJu1FelB07U2F6RG5JamJv2CxBoH7THulnbWhoCOvybnzs5tWKdb"
    b"gyCwf16WyrShuT1ZYcncDV3RIQjGAdJ2s6bRU4IBzYnOBL1YhUdRGBYsNgWy0jrI5OKPkW+l1/BYw1Rxo/Q3RskaMJmgF27HZytSdkfmdclEb2QI"
    b"Pa5aX+GitzfOSiReltuqzSa6SpAC1E0WhRHLHkfplZHW33UZeaCwt76LjxEp54GPFIlsUOx0aowIzss6vIZ7KUNHM1mAV+Q37cdV8UYempo5WLmp"
    b"pVuD4PnIKI6tujpaf2MteYxEH+4mGrg6hsywG9+gVzZcgO+v1xCoh4sqrmjn1IedPDuL6nHz4btBc/1m/aWf2ckIotmUjki/h64w9hfTh/gBDZJ0"
    b"Jbzu9gSeTv0MVNoffR7Sy+pTszLxv5+vaoH93NPKAGficD3L5xmzQrjsH4jPELW5t4TV933QrMh9+Bt+g/IP7fj5myzPVQgf1Zqb5iMTtPX4ktHk"
    b"Y5LfGM3El/PtPo6M74p5z438w7m0In1c223tcmMYEJMhHCLZ/hSzbdzy7s2cwDIBOeX7hNdEvHqegg21/f5oTmJm0NptxXyHEKE/UCH5BfGRwCG4"
    b"WBCabiFzfaAS9zIHqRKyFl6RAwF8484M/46GKp2NUhuyY7+xzt2kL11q6HHEfnjwkaonGNbRmbkXPwcIa0LaJLAia4tGYZy73szhOmmcF/1Lefs4"
    b"Mno4afscRx0b5cyRNdhcpgWTGx+yWxnk55LxFbejSzmVgBJl1k/5o6lx8yNuxZo/4mb44gAah1hhVBFiBfKDMl8lVngEDoBpRLU7ALXSRJOmHeRW"
    b"NHOzkLiaxh/nnTEmZQl+vBcL4X2+HPPcsbSM84yA73tW1qw6BqFmHNP/oo0PIp8wzZ8NfcF2+9a+5NGQixIerl+y5sgxYcM/HsjxtWkjUma7/uZy"
    b"TNrBe6tscE/tX0k6AT19ZSOpf0cKtHY0SUkFphfl1fGJoismLk+96MEqOwUBsJMvAe0zsW7yuAw0ybEgNkRuQVSaKIRfrDdmogcYS/GKeJih/s4z"
    b"wReYOrbMMZB476xxteZvdk13wVUT+QuwNj0VYTIJspQq47fo6/DcooxrMn/b023ojj/4lpO5IzN/sr0Vq0SgEHbAtnQb9jaM9Sfvm2u8Gvz4/2p9"
    b"dgnWgRqdc/lVp6V4cVzjyKnLWtbh55NUQhC6tJFMJb+XPy/9/oTGmBr0Ks+/Q3qEsf628T1t6gwodk79fENGNS1uXjSbZLn25qDHu7n/CDPX/VKr"
    b"7mEBP4ES2jV/A2N9RD5c22uHEo7UAx23jIrAHXlAgJi96pRqxIuPuPjFoDSstxrJIt5Sb9RxAH2+ooXx+tR0szrmfhI+MZUEWaOtHitiz6x0IWAZ"
    b"gF66t/9ZyO2ZOJ1Ria6TzFerAWRJ6A1nbgYMLfIZwt4cZn8wlSCv4uW6Pl8oU1Q527mvYE8gPAR6W2OV5Glykz4GDHDLTAlUloaPO5pTcMWQ8oOU"
    b"0am+OBblP13DmYmTElKftw4v1GapuW9JYWmqqVCudqCNwRYjmjintDuV0FJuPow8xNhhDwB0Or6dtPn/M30HEyMfi2mb0q6+ciy3l/mKuOdc/OAc"
    b"xyCDy+do0qRRx6qG40CitJ+wQWq5dB6FRUVtkkeVfB1dR81pqEAtz21s/+lTyC3WWzlGmQqzMFYICWe81oofPu/Kc9VGZQ9p/aZWlxowYRXh9v7g"
    b"h7YZtKSDmeGj02aJyHkGJl6Mn2etekuPJIzAbm4Z6qLwoKPfGQ6zuNfeMa1ODjFQ2qrObrrZVkTmkh1qWURWSdf6MQ3GBYP2GZibXmISONLVgSFD"
    b"VLpgrHqSVdS3nOA4qj++kRzzW+uGMnpJY+FJz5eFkGzIGv8Ubpb2LOhgvBk3SimV1cAEAPR/WJOlu30+GKRf5s+XyEQ8pQmJQCf2wdFohzT/f+3N"
    b"5J6vOX5cKm0h8CVstq4/0LaSlbMACXqnYhqMXwObg8qMVldnaxhTThadE5Oa2zVO2DjkRFk3iK2HwSZY0U+BTg8leNkYKIx2VXH2I/uULRbYpfxj"
    b"WeCTkJ2QqLPZB6CNDflv8b9zQOHSU9MnbdmcxdQg31o94OTTAKZgW6dsNs699A3902CRd2YgEbN1W1h/yiOV7zpF0vSwVxXL+D8ZiVaO8LALG821"
    b"sEn5aTnRSKVBQOTZr3XVW5Qb4PlqXjYYz8mIPb7eTCCQ2rAfgRp8Hstk1TFRYdhQyoPoRGy9jA87BrHUWppt55v7hM5jJtMouRL7mda9auiyaJG1"
    b"WimdetMQ1NqgqOC33hBHHD3JiN03mc79uoPO+H4g1vXibzzUaCRGeVII+zuSPF2iNKB398gWbnwJCE5LraO6c4Evu72k0IdZgpepvfSym7Ho08wV"
    b"OaFz2SlOlB1JmiAiLx/HxYP63bh90VRLIu7/KTelqFxcAGGKKw5qmGKD24CYnqflVqdFyyg0c0sjhfHqtbljH0zX79EUQnY3zGZZ9geIUhIEEhfm"
    b"41dpIg63lYywC4nH+ldtmkG7g4ogch75PrJYMq/byW8QFVWZTTGE3JEn0/rnGyBk9iGBRlGtbCIbTpJ4IzkhkOHsBdNFxy5CmgeICsFHuPE9ZYLu"
    b"0fTQJGtSWkSDugqlo6+T5B3wjqkdf75TjX74TH2syK0z2W5aMt6er4Zw7fRh3t9arH9d1/S1fqMkzoAX8dMKXG+Y5feRV2rnfnJ8Rkqa9Fn2bYxu"
    b"np8Mr38o7I5KjZZTxxfPz9rszPy21Sa0L0SRlwNBH9FG6ggSv1XjqoajW0J5Cef1OIq2j1YfKLni6g4VKFOXGLxzkwyCYyqNPYhh0m8nLIpl9W4v"
    b"LHkT1Zw5FrJIEsE9FOVH9zKZDYXWf9Vk2J9oLrMyzbT5PC0Ix48buk8+h45OoNY6/To4SO3uLnyWZNhNPnxWqM3tZbmnnlnSwBky/+H6zsAmLFLi"
    b"cAr7Q0O/5KdrsFqXpxU+BOIjUDdAvLXifqRnMvgPtZA+qt+IpnSgUs26rCPjt9OO+A1Xmiyi3r1dgVrwULukAnP6h/76j08h8y8Yl21JxaE7XZJT"
    b"EbveIAX+bYrpLdKrJrUNg1U3FiaOxEbmAO61ajyBPisSZD8xO8pEgXp15QDAmJ+oNGtxjubeEmSbGxsk5mqMovoa1vNvbDNikH5Y5lpQRleXUyGw"
    b"tka9RrR2ldvN9PO2phAzAEe0F6oJdiljxZSEO1KMZzywkidUfZczq2+0/ROprI0cbIDI1EjBKEB0qmNwHnLom731Nc6pLDeJoBzBOfq46L2oDmb9"
    b"xPpj4W7qS5dfnCeFRkKHsHL4C6as7nto94wd+dxji6g+ZNSA7Hw3n6gxf+lIwBeGSD38QO4872IK6qeF4cAPsdvk9q+iDWgiVKDND7pbsqu4P50E"
    b"6Uz96mvW7CuvMNAREEha5R7PNCa8/LxvyevD79O266UpfrRUGejfxorflzAhCY1tRvcID6o/s2EhLz+jqF3LJpTAeOXGmxvLsJsgJhO5YjEWBxCu"
    b"p/8qEPwLG51J3WWjDNdpg5xOfvAvG3wHw6dX1aob/n0iRrcyJHMCi1IVSI77xo9Kik5xdpw2qptXcs8QRvD9DtuZlyzdL/t/yI5553oXtlceGS86"
    b"CmW/RuBtEBdWOJ967tNbv/BlUJLQoE4L3nhIRTP7QGCGjfhzN6M5EtwOkzqh1illLUdkWJXd3rB9RI3n0fZG3VQLXWCbJPyu91Mo0aKJ1PkY5WcH"
    b"LoP6XOIh1oWr07e9W2K2tLW3GrbL8k0i0PRNBuzxtSQ4zxlTzaTI8WtZdH6fO414c4uQ4OWK0l0f2+puI9YP1sIsWtsud7fZ8SH13vAhAtYv6B17"
    b"wL7E1r2VV9lMKiXwAm3lnHF9D0stw9sB2M6fJPjKqjGI+H4D+Gj/BLVVp64SBYeMeHKyuLljnpe+XX5IlkCPg6uT+bd61TcsebmI6nFRC1NvsTGs"
    b"7k1Sxw5lKq/uYBJHzTH/GnEH+TWQdk7tqHESwzVCL4YXfEwZKYMZqAstJ4AxN44y4HTo/xil+DbTLprteWzBU7Td6EVOsOSSfmFx5QoWoIariek/"
    b"YnqONis53lFy8W/gz2ZX6g9RgAYx34U/ccliUX4JD99Cgx1IUW7rdqSPGx+E0AXLNdhpD70DTg3WfbhQrepJb1H5KUsxG0+dFeXRMLiTNSfBLe+V"
    b"vMHz5FQlgpcA2+llsLL8h7VGicK9Vps7X5vK6Up7Wm+7kvlY/sHgMLcUJng23fB5akykrhEEJVGz1jqOF9UAjRzo4hsaW/f5xjt9JH3MbeLAt6Mt"
    b"+ZEmJLdK9H1OhAFtKxF5/uR6XYLKBuQ4NwbTf+gt3pC+ay+oTRTyCTwlXrw1Kcb39nvcIDQ6AE+t63TMU5D1VYSXZlvchGCloFdN5U6bRyruIRmS"
    b"9RO+rIeo+Ei/5OGwRNyAoufOmorGF6H58otQpRFOmEoimXSkNnuCxJ1gribJ2s9yeGw0B1+DN78eVziSucrFurrGfm9aW9eI99pst22LftHdG59S"
    b"tfzmx710rX4VJ36JsN013gxUDWKDXueuM0mDWiSRdjvc63zKaH3aeqPnTcA/UjR7GOQNFMm6kXwZ+h5yxDcpokDb/MB3GqObRlEi6BLP1LJ/WPCh"
    b"bhMr5tOzmSnY7uZ3K2Iyanzfsj+7fe33SeUavxeinrE33ejuafIC4Xm+Q2KTBPDu5TQCjN2bjKfuwPKRmUEe636IwzlSng9Wo4tAKat+N6Wwli3r"
    b"H6JSIeVTcfqwtuDPEduE0qP5UvlQUSWmn9HM32otPTDzmfod7Zg4D6PJEpl1dqW0OzO3UDNU8NRkoCzrXkXtg+5dFaGfiTMmXDITxLG6PrTx9rOI"
    b"vI1xrHpd8Du2+MIiZPOwwisfv/b3OXR7jw99DEAenf1dChVaLsAsmnQOh0VVi7LC9tQa6ZgT2xzFov2i1xJfZGL2qyrIQFF8NVgirdxgvxFsUmiv"
    b"RwXwuFsQc55eUmLAtaexU/E8uf2HmRkZrVcPBD+QNuc7R9mfKlqioJXS/eJm1GPsZQJZgU+1my9GNdvLWZ3aPsc0V9cbMwc+ziCZE1/wfiu7jU0q"
    b"hFdksGWFX0aiVKDyCjJeAupuozfV9323bfmaTmhtr2IKb7rpuk95AZj/NY4RaPzWaPbAP4+wZy/qCJ8FLFKsguWMY+OV18veWdJZFEUeU4iO0/Lq"
    b"SOaX54vrWhB/l6We9SIGf7QWgOZnBB/8EHsDu4MlVsXxqIJN4h7GF4q8OOh4+EbF9JKC3TnlESAh+zzWrP+4+cRghgOfmGxYrFl1t6yn/gd4yEeA"
    b"oBz+6rh2T+U8C7wIu3JItRgpHJRqf8l4xiGaBxMalH0MIgkRVHcNooTf3izLyMk/Sj7bHoOhgEPLde9qShSfjSXzJfrtK4iFVCUXsiW/+BR6108v"
    b"OzKPsA9jpIE8q2FndQAiB/vTXwfzQWg0S0+oxeKSmePke4/a5KLaEoCJa+c/2OsLPQOBdtiQj2FK5MKd6g5ok4V2CBla37qm+j/i3rTJcSQ7EPye"
    b"v4IVpS5GNC8AJHhEZGQuGbzPIBk8a3PaQAIkEQQBEgDPyDDrVo+kWZNWPZJpbda0ptFoZ22+zJdSq0tqdUvdZvoFmX9Bv2SfuwMgACKO6i7b7erM"
    b"BBx+PH/+bn/uPEgRvru70SOgWhSqOmyBDT2Yte6723Uv1lhqzS6YdKX+9HbSluX43arI1GbdSvF2k11r612voOwry9yqt+6VO4w2zDaH2WphVhmX"
    b"bsrDlprRot05ONPrWovtNSK92GYLpk6g197d3lboFTtJ7PftzvCgBZjtdN6+38Rvt4t2vN3p8mkeTLLWbJ6lY00uz1eLu8SqnBvH5IJal5hCaVwp"
    b"xuPKRJ7213Rr3aAyOZof0aOUdMOmborKYSRxnXnjpkGLpWFHU7Ptfl4tbTb3YL1M1s3MvpkqKdVNrLovHBrpkT5qFvvyfaDW0Oo3mwPH5wPxzqZf"
    b"r1WS8ybdL+jFeETt5G/zEZ3K3FKRPts/VDpSj+IOHXATlqvOsLvLjzODblQtLOhupl9oiMAhlUX5kOAK0QWbnS6nS3a0aueTxUA0k9z0Uvn4pF5a"
    b"rZqdHQA2G3YL3LYTnyfrUb2fjDap28owQ8mJBr1IU205n9s0WlEh3ptXGstBsTHl7lgQo/Vd+pDctzU+R8cid9NmIFJdD7KCNqkq7Uxfp9PjnJ7N"
    b"NPIt4YaejNe5+OD+cF/r3t21hv0CN5QaM1lTppFoqjKMgKkmj6s3gxZw+G2jNuYrU5rp7YuTefc2W2hm0go1KM77Unm8Q4m0nYKudm66k00kHiiO"
    b"B7zA5Gux4aiwZpKT+/mwTh/KjeEyJskMW0/KHKWnJ+NDN7nbbu7nSqyT4tKSVI1XKotVCwyJfr0s5ZRhLLtUG9Qskzqs8pPYJqqLrW67OezVp9yC"
    b"ng1ve4tdXSq2Z/e7tU4vusPBmhJzm2VaKuZWJWbF3FYro8Ckyd7lYmq21qyvh3l60dsI3egslV+1mjO+k5pNuZvVatHabxf3uUyzsuge6o1qnNtE"
    b"WunRbjNbHfTe5j7aisi1u1o1MhJvh52OTGeq+WarO2rkugOtXRu1C8lKLxaT66n+ffLmJrCuFeluIN2d3OkgrCiql6H3W2XLtMbjyn17zmS7otq5"
    b"ZaY8mIWD7Czf2ccClWQkURve68VqbRVIqO167k6TcveZeYFX8/lIolesFeuDxu02G5u1xeq83L/tT9ud8hCoNE1Ph+uiOh6J7DIR78f5SCDRGs6W"
    b"/KwRHTQoOnIoVNmdRDUqd438qt5NNwV+0T4AyebGKXXKtrfzWGCdWdaEXX20OTDcTaWgFW5ue9HJsDcu3YOU5g68XNVuNx11KOX2CWHPxvSaPiyN"
    b"pG2dGwYGPFj18VVE0ZRyt0ZPAv1WP18QC5vFsjCprxrNWqk0G+4qCXq3k1l6OKFKy+wwtp6uqtkCO58veqN4ZtktqQl6Ea33k63R4a7e2EZkSp+P"
    b"u/f5UpO9GUnFQrfX6kjNqLYqDqJcnNUTme2iW7nrqIl6Mt+Vli1uXJk12UDgkGyXIrHcuLdp0JpCyVx+1dWit0Jrurq9pzsiq9EDjZlxheYoKpf6"
    b"1X2eK+UZLZaJdGOdTh4kkTiPzPb3y1KF5zfDzG2mnVB7fInRWH7ZrvYWamG9GC334qAwaIxWQznBRHeVdvb2ZpjkmY6cWacTCVFuR5Z5DcR5bKTR"
    b"s/tCuXGrFutDfVjM5NlOYZKIRsfLaX59OxUK8fXo0FqvalEhkrubDgbNWpfSF500nSw1VjrXXN/1e7X1fWO+3rVz69Hk9lYG1kgIqf1Bm4HtqFWl"
    b"aqQ/F1QdTOYbZbFY09VmIsYMouy0tynOpionzrXufnsf4G+kWJOP9avD/nC/WpSbS1pnVjmlHL2LpeILdUsPxeb9PhaP7Nfdmlaf7u7F0bIXpzeZ"
    b"+5zOl2Jah97Jk8Qmozbq981uahZPrQOtEZXv1qTo7I6N15UaV23GlVqtOeGzw1yX7tPpTj6r9QZTfRooJ+/YUTfWLDIL6m4cG4vJSbSxLNzf5yq5"
    b"Hjiww5xaiTB0f3zbSE/uYtyN2s8v8vH9KA66ZdmNtSqreSFb3XRz6UxBXEgCO2A0dd+8b3Q6I3Wbm3SWs11t1N3V28vNqjDsp9T4tjtRh+KuHhve"
    b"V+j2Af14QrKf32r5dFnLrdVmSuDp9YjZ5cV5rBlb1zl2o2YKU6Uwjc5nrT0INCWmHbR9JRdXFzsuKaZqSnImNpURP4ofGp3YJr8eZtbDRTEqpUdD"
    b"JTNfV6Ve7kZJ1SYUf6/xG60RY+qrYXcRzazKSrLf0WvzjTzOVm7mm94mktT39X7sMKxzKzZfYYTSqtRNy6pckcFpUPlklV5k8pX7YW7Xng6ymWpW"
    b"j/cSk1iFnY+nW1afLW76h3s5klko0cXNvhFIyPHIODPnFqv7OzmhRAf9ZSIQpdi5Csy+XmnqzR5URanEHZbljHyfyjOLXLrZLewaC0Hu9GWplmrE"
    b"4kkmn8302LJUbAg3m/yBFte3u0ApPq/m9e40xjfu9veJXKWX42dbLhvRlE6Clyv64ZBS93dlVpovEvpUnKeU7E0mN5gv2jf1dW4e3dZzoxEXKGml"
    b"7oyp7LIaKCi6VM8J/H17dRddzKrlTrNfzMGSNm7R/stqXOw2a9UDqI1Mv7hKSYGmNqDjk0x+SNVW1cYqn1OlcUEZlbJ8ptFO92NrMZNYlrReUpsu"
    b"gMN7gRlVnagNJl0tt4a3NW2krpezSUEqpOZNkRFn8aFCxdv7wUjKROOz3jwncmKtu03e52exREBvdBva/TI5r2XL9eFttjGLs/22QtFJbr5bFYTc"
    b"LtqPLLaqNBjJSlGdzZuD9bQY2xwiwqo514eadJ9epjaZ7ELKtXeFWmfPNJqzpiRXm7sZHb9LRO/LfP8+Ia7VcqM8Xjbu8tWdltw2irMuU7mp8L3F"
    b"rbatNOMSo3W6K76f3EoFZprr81nxVs/e3Q+5vpzNNwrKYkp1SznxvlcfZbOZeBv9iHBmGqBK1dTgXtpM78ZJNZlr5ALCekIN4gM+s63Pb2FdbqOB"
    b"2TCVqqZjyXx8db+o31f3XGp1XyrIzKI9qK+lTroco+vJzmFeXVY5qVJIxajbWrtRvi3mEnJEYjPqaJnOKVppxaVG1TtYzPvDtjlP3N5SaC8yn9Yr"
    b"k3FLB+U/ZpSbiDLg5UGT2gw3h0R/ohTowKqd2qlABsteROgkttWFulIHXKDa5DmlN5jf1+Lz7H1nlF3NqwdJ41uR+ZhaMbykria3XJzKcLnbPB8b"
    b"FQNTuSdltWmEHsySgXJ5EohnNrku02wUSr1SA5alzCc3UZgXuylNEgElFevw03lhu4v0UuBHTgcdkS8Xet3hKlHR1I1425F3k3Zn003G8/eTfEKt"
    b"RalWtq9OSguFaxe2Ob6hFTKVcl+P9MW1rA5zMaYDapMTbirrRCG1lwvz1k27Uor2wZDlS1SPk5lBuxa9W4Kxwa0obZi/0Zl+tB6439w0WHE1kNuj"
    b"7UxgaoF0ZUCXZvxwNeqlYuKA26aSLW4XU/aHdmuVlmv3ar5QFgqVzc2h2a4l2verQKF6H1D2VWahN6T1TCqv4zn2UJYisigOpAzHd7ryffmmLPPp"
    b"Veq2xdwkOw2ptO2059FdOx+PrW6SapOdlNh5uxAdDxL0TXzUuuFu+/lknGro3HY5iSzuM7yQrwz2k0BApdnBsMAvuin+kGNzzcQoLReybJrma2qc"
    b"ZqJaQJx2bmMiiIxecTZZ0LfrkX7DTvZb7WY6PayrVWm1G1U3gViiHm1PyrOb7f1+24mpkbkyAm1W2d8UVt3FsFEXk5t4qsStN9Iw3s6nhcxiwXXv"
    b"buuV9SCWb8Zny1Iyxg6T82U7va7V4+XsXW+Vuqt1B/W0MM5o/fpocDgEmpF9Y34b6CWGmftdKt1Ka0V9vondqpnBaFwZJw/j5Gid3DQSycC2ryUW"
    b"+f4oifhOFkGhVvsxlSrmpvfL1mjYF4fbQ7IoTXL0XYw+FDV9MJ5qo+lAbGtdVpx3Oxsl2R636T2fugtIO7mTvVWa844YuW9FJ1KW2+Q3pValPp21"
    b"khsxMO4lhXY8v0gNN+quQucn+ZJ+W40lG1pJn3eZSKBQWsTrFfnQpoub25tlR57v51R5tErkY9W74bSTqykpKjrMl3pN4b7bV+tsRpaajaY+7+nR"
    b"nhQIzMs3udWqPOhuB9yNvAuUZ8XbyF10msrX8p1ZZ1RLLdddFbzxfnMybK6lyi4/qhaYRWI7nE5jdGO9izbnmWQqD4qE55nRJrrajxrFOZuJ9Rpt"
    b"oIPcNr2RBt12fcLqDaoy7hYAJZ3lpjNacVS0fLhvswGBLVYLucWmOqk1bvPU+mbTkEeqxjdqperNsisVxNlaFG4C3cy0su0n9rt5oLqZ34KGbFYq"
    b"sxLHq/UOt6wn1B0I8fjdugNAxKdbRU5lm530lJqum90mxd/1puDqL+d5ta+UirISY+WMFFn1+ot2lI5wyWwJXVCdTO2KVLKfkBKj4Tg6XtwNIyV5"
    b"1b8pcXq1k72/WdTZya0UW5RnATYt9Av96GSRTpVuBnwq0qFL/HJYA7vgVuqWwPaYMapI32bKQ7W+XE0aVFJLFO+0Cb1u3O5Ld5NU/HbETOXVYjkf"
    b"FNbdFRfPUI278S6/4nr51S7fSUWTpaWeHSgxala74QfKfTfX7e4ad+WVkh8GqrMJyzGrZb+iBm5bnftZaxZtzAtqjz5UVKY722g1phUrdiS1N6Xb"
    b"Fa5e6eU30kSWbvubWfbQYOUcX2nmErVtpRgbBu60gj6LKflKsbyaHpTKWFboADOPBqK7oT7aL7isfh+YJHKMWqdrd4N2rpvdJdXD4T4uUC1Gq1R7"
    b"3F2H07bxbLtVSNzdbMD4zo0n4/KgKa0LxZgeW+tJtrtTC+jnU6RyNymz1dauL+jj5Y7JJ/fd9eK+OVdbUakCou4wXdLj8SjXvplSsWKdBTc5vtu3"
    b"qrPZfK1URmk91yjM9+geTy66nY0C8xIDbl+bUbaKxMnVUiRQrbb3605Zq2QDmUxgSvcX24k+7qSlTl3XR4wUU+vx+bTKj/rC3UQtV+8rVCSuNdf6"
    b"7ZYS+iBs2515NdG8qzcTS3CiUpN5vTUdRlaRQqt2s5/c7le16Ty25NuTFd3U1SzFN/VhP5c+ZLRYua1kV6WD0KK0Wbm3XyZuDrm9UC6kskVtwEdn"
    b"zCYmsNRCaqYkvd8OjArafKbwKsNzpdtkutIR76P9u3Sz020OutnGXWSZbVZ3GU1L62JaTo+lDtU+JBv7SGlQmWi5O6aFMtmS0SFwRr4kNpLLROmm"
    b"O+/XhnNpnOJi+ex43e2tc0Jymlm19OIQLKfGdBFNrLWOmErvCuUIq8h3Uje+q05uY/WbMhXZt5OpWn+kHiaFXqAZreznemWYGR5qd4vebexAbdLV"
    b"fHfaH5fumllmyE+p++JSWDC9qFy4V8c6L4zL6UROPCzovpgYacN4lp6Mk2u9epvYiLuO2ImhW3I6/KYmb3P3694BZYoNepNbMQtGVYRtNAbxFUdn"
    b"YpssXaY4qrdmq8KGyuZSOYVKdDoDoasXRqPFTaMyqNfn0hAU9Cg/iN8kiykqmR1NR+0unS3fRkt8/mZVp8vRekmv7tvKflSsSY1hTCvMZrMd+lnL"
    b"TL4Rm6fzqwI3W9YHa702VaY33XZD6weWyeWslu4p0R4IjYIq5oTb8W0gke8NdhG2nI5E08y6WIvn5tP6Ynnf3tfuKjdpbVfc04eoUr8pHWpZcEkP"
    b"Jao22EfrxXJylZkHVL1Tzsx3O+mud5Pb5wvDck1rrelsUwmsY/o639OX6n6YT26E202RncfBxlvE1yUmktvH6dJ+Ih1yKXqqd2vLwCop6TGmstdr"
    b"6QyrFnUm2dgdJrtWKZ9bBO6k/mE/q/bTnXRzVk0KcWpZr22aAxA7GaV+G2ksD+1JerMozDrdA7PaJdT4Ybhfb9upUr9Sa/TRjdpZTdiwuWRfoev6"
    b"JL6ZldPZqcQ0bquBQVWN7AtCiue2IGP66dR02iy106mA0B1rO6pHC+t08hCZNCI7qVFqRKl6siA0tRvm0BqOdzdrea2PmXRfjrP3qdygejvXhOKe"
    b"4Rb7ujqf3+e689aw2xUmareRb3a3rbsVqPNubF8Yz7aj4jaxGmpVOlBfjRgqS8W5TXVZy6ziFXk2SuZH81432akmR4s9J2QrajnT2k2zDLtHh5aH"
    b"K6p4V4xWpNvcob9r9/f5WWrbjjToe+W+EOlPureJWkycV2oMtaGzk0DsfpzNNcbgHnCb3TwrKJVeacfOE8X5jJ1nOWo0W1KtVmO22uoBZr0qpW7H"
    b"6xibzifZ6nInjWY8dctkUt10oqZqlaLemcfp2W7WBz4c3gmUep8Y7Q+H2/66A27Whmvf3XLo2HIlLsXvh/Lhblrql5lyVi1Oxv37eDWQBcOQyyz0"
    b"cnYVv+vEtSw1Xt+uc5WdRqXK1c2kutjLTXqe3he7CRooTN8x3Kw4zFW58n7DV7LaahFQY4t5oZgWxxlhMY63GbY4EJp3hZ0qrMeNpkRRsdy6Nrpr"
    b"ZabUVm3MNlKmv2ykp9V2Mb3rFotZsVjJNdn8Qu4Vt7v2pJm6zcWKmW4gdTuj+rNJW94Uul2tlVbkwzabE8fl5X1zzU0H1GBe61XL/Xa/x4+KVbBz"
    b"F/uKdKPU1svy9Paevsm0E3xbnIsbtZRpNsD7LgHLlEc389VAK7U3rMhzKRRhGzD7XSEq7zLlUVaf6HTgUBnvhywb2w4HxdF6Oe0yemzJ6WBPFMHk"
    b"LM3YG2k562mDhKb0J8MUN17kuLZ0Ty8CUakaUHoZXUxEq7TePdD3sigpPX3RKuRvlr3GMr+XuN5MYxL5aja52SZYfjXeFLRANb9OllN31d2qv6pF"
    b"5BiTWXGxHXfIVmvqKEcLoP5by7vxrFQ+NDelYqq1XfKM3m2l1OZ2kW3lqxUwWHojSVzeaqwM7pfKDrX7bZSb5uvyjstN9Bt5uir1uVIvOWoVpCQr"
    b"p2KBYpSb5A6T8qCiVJnydFrar+rFAhdb7e7yUeZO5eVqBBzjbC6/upOnSmcn5NOtXYAbp+e3rFC4L01LYqvQzdVy3Vr5pp1vF/Llymq/mlNcPaNE"
    b"B8tGvZxR2bk4P8wzlVqz3AuUWu3uiupMe/3xYtE4yFR5OJmx2UJ7crNoNsV5W221q3fzZa4a77bL6267NOyKuUpjsLvZAsqX9dWqxXGrVi++agmF"
    b"Vau1AC17GJe342J5tu5LscBkms9UuwrNDfkZxfLrDYgbbjKZ1nKdwl1Z2xVEQON2WGeKbakgzWrMqL4YTarTeafVjld6YKyJ3c5uvF0u6cJhlFpn"
    b"o8lAvZLcDwbNm/sSlYnfNHP7eq3REltbepAZzNuV+t1dNXYzmGRK9fjdKq0sK/F8cdDOS5n8MDoXKSlXGhTUXUYKrAab6LRQn9WbN011xOiR6a5+"
    b"V9gri1WbuR2XUaCqNRTanQFd6dzMG5VK7TAvFHL3+dV2NGXnlehSHjIlcJnWaaUz3TfSSqNdrDSr09K40y7nF7djuXzTTGaVcnlczq9yd63YTOxS"
    b"2y1bb2d6/a7QTwQizfi4tWhVdZ065PibZHXLTvKDQC7SmSTut5Ht7bTYlgMzOh2Tk71aStsOu6uJsk+Da7LQO+PSbFaOr6vpWVssSe3qbD7qjpvD"
    b"4qQsd6YFZblQ9Z6Yz8RAA+82ybZcU7s7gZeT3cYw0V40IoDB0Xq2b/Q2jarISoHG9qYXEWeBRHyij1ix2pqN5/kErcTy8ra3pTplZSwm7zaHQqN8"
    b"x0eKC3GuvfpXLWLoVy1YBv2sBH2TpELwVxr//ASNfsKCyeaoEJPFvzqRjseoUDqewr9AkWNyIfgr//jmzaWqKPrDWJEUNaSNZ8JCuFRkae+T0K9M"
    b"XIVCojy//JJJMvEoA2+aMtEvv4wD1cV5eF2sdYGH91ScTcTgXRJl4fJLfsKPBRZeJ/hV4ISkIMDraHr55SQxiU84eFlyS0GF98kEteM28EgJ3CRF"
    b"3khHozGX5FFH3HgsyDBwgmJjSd4qYC6/ZPlYLJHCJbq4QaMJQmKC2qjKFvpMTtjJCN5gZmOYSJxlGQwpr6BXqMxPogg0DsEymnCTMbzpIhpsEp3Q"
    b"kziuC298ko8KFJozp87xpNgJel2qIpTsL7+MxWN0DE1mpMu6sNPNuYmythTG6Jc8VHEJAHJsasRxtg8TUZKgw7GQmmAUj1VFkkL6bL0YAQpYAAmN"
    b"s+VUGRCQYBNM3HjF+BxNWAH1ps04HmZM+ZjEcudLxOGvUJSBv7+MpqLRGMuyQcrHwjudRJ9S+EsiSkf5KMLWWrwMcculJIS0vaYLi2AGlmBe48Zt"
    b"/JpXZD14/G0SeBSmiuDrlM6CGidrIU1QxQnGnA5dQGe2CrhJkHQLn+wN0I+TXNIAa4QOxxjfhlPPESgXxm+f7GV9JmiidikrsnCFafSS1AHYLq5G"
    b"3Hg+VZW1DCQopISEMHkk5Pw1+uUTg0aup6ogyB8ejkQUjQEZjexExCRZITa2Ux6XHMdGCTtZMYiwLLKigY6jR7KKxeICy3uNrmBWtQ+fgrXAS2gN"
    b"n6RiLM3bh+cpjk8KtuEncSHJp6zhx/A+OQ6folguyngNP5LWjsFjiTifGtsHj8ZZPplyzn3E80n73FngkuPco8DBNpaCyfAp+vHNDx9Gyi6kiQdR"
    b"nl6OFJUX1BCUPM70hRQcKfz+AfhkKsqX1NVClENbkddnxvPM+kmbH1yFtsJoLgJXYApYwIRmqENO1kVOEjlN4B9xZ7bFVzkevoWm6F+Y1LkggZWg"
    b"CT5O9yXZH/ho9gdBWD9+Ikx8VFCHBdGWnAoVfSz7g4vgM63RL+xAW2D9kRB3t41DWyQGUojsRmtdV+SgKC/XelBbL5BIwL/rcynKMyB13aBe4+3R"
    b"qG/WHK9VDb4uFRHxivH1gSARcGSbK+IE4/slL2rcSBJ4szkvTLi1ZHZ+OVHGay20ETURKplDuUoxwK4yXXUWPChrHVMGkiaaIom8waiEhi6ujO8h"
    b"UFKaoKNqj9pm+mD+KNFIAll7NZGEHYF+RgdnTHAWDS6DE3G6VgWLMNxoMWlB55ahGZAI1kkhgknbWpj40pX1eIapFma/4GRxuZY49HKCMGXJjUV9"
    b"fxmOJR+RQnUulbIR1ImkbENblVsC5e23UC48htEUHvA86Mewpj4sFU3EY3EjQAuowisQ6YAAbq0rV4S+6eXuyqRueDR7vpyJPC/IV2MgNdCEUBG3"
    b"PGepH1xcbWeiDmIYQEQ//IRgeHzzNWnwwUIqwuQX4mKpqDqwxmNYHD8YIyZtQ6JnrF6wAAUNpMyFS6AWhLUbhEajzOBGOhxnzRK0omOYPiY7e+E9"
    b"ECkpBSTsFyNF0jwwYbK3AQnlnvpjeAQLyIM5IxuAM6kj4Oj58U1YA/oSHo7SYTO7Or7w8GYTHtSViZqpKvJX6K8QKBwoAWSC4NIuofKC251TQXqi"
    b"XvjwIt2vNV2c7EOA8IV2iahZUK9AzExlZ9EUEEGjBVxyPI/E0VjiFstzGkg9GAsnN7MgG1vuLnxGcRwXM5ttMEEdi2ExgnQ4AZUZVArz24oy6Gxj"
    b"/gDeOZKAQZqJoe/mVK3yRBKNYU0TEeJTkpTC7BbiRVUg3AA8s17IJ/RnEyyEpUdTUKtE7NAubkdrb34MIWG51i4ZMCiusNgn1gepSV7QBMGsenDA"
    b"+xxubfDHGRuuwaRh8DCGSgFWXpxANyHQncyHUy9soudNGHE7suAMpEejR6KL0tYor5o8olcHzcHTWHBO7gQgZFpeOEwZZFKbBo94EC5pBJIk6NAc"
    b"CwGEghACDctYk/4dvwWXMH8HjvxanKgDmscwWTDoZG5h/MAc6Tzu7ihMnwwWphhWWDhGiCfYxzAQjwbEFAzrCoxAeoU5iCCAQvJ6AbJzfKlzIxC6"
    b"KnrXrBZ2ANBSOnpmKGulo8hyfXERvFHqXBs0TQ85GgaunymqG57Tmo4Vwl7OxWMYDxpEWH2KgqIvk4TRzcN3IDTQCqezxv7TxZFJjH59Nk0Qt2kC"
    b"eH60IHd2T1MvodyODFPpey+DNYbvVL6zNvnOInBI6xkSSsGwoaLx28NJ58QUtRBjB8iwW72gZLCQVWDGJ7IROMghmLzlJZZNKZssYkAE+xjsRsWx"
    b"itKV5dMSDncqgPo09QxgQ0d2OCa10EjQt+CbkFHQYh0FVVjYCyPQWg+ndGgXFZSbmRKUi7ujbu4O0wzwNnJQQ9iEQiGGy/USiGkMxjVSuspaHQuv"
    b"EtvIvHD1hA0N95Dg35jyhMBNnwqBR2NgOwHHbASMnj3oEJpJnDbzwpNl5CXANQrPBI5HqHmdPkKIJVZpCFYYiRMwW21ig2h0RAhBJhwDRR/Futkl"
    b"WaOnopV1z5yFmZuw+cwxjB8DNRmL+NQw1zGwhG7NQJTxeE9NxE10RvHRZGAop9bF7yalI0nAnioL1kPQPrewrKGZntMTr9eSXiLdpoyOEv1ZcWaf"
    b"cszO3Kb68Za1QERgSwMKwagIhrUtp4MHrDnpyeCKR6Pm77lUqLdnAPouxorDekURILfJFU05VzLqWkk2xr4kWkzDwWuVCD6e0U6nq202gj70868R"
    b"/YSWqqBpAn+tq2vhw8VTygLk5rOawlpIj06DT396nW46XY3n9JPdeCaC/8nhMe48ddxzbYjEeIqAnlCZQLHg0z8841AR/ej2qUypiNwihg3HfhCM"
    b"UtiVwTIVSRM77Ws6p+qmMnYoaJtX8xiWRE0fcyoYXkbAFOw3u9vzfTBH0unGgMdBpJ/vy2iMGcUYij31X024HsicNEGawJRUAaTCK0wLkFsoFEGC"
    b"vQ/kH5AroekasRQJIXihxgID10BvRrx4JMy4jQiriWQIJ8pXxz4JplAczVboYAyEE59D1tnBu7w0AzFW82CYF2AUCYXiPD4bPJ44sngCCcXn+yQh"
    b"7xd6JpVOCdrTO33GsDVFOgbJFEko/mh0Yco06grXCBGWuJyIO4EnNg9e9ktJmOgusQlqmsRGjW5jDCmTlDEoKgMzCVKmCgtFN8dPsmahJIAtZkFl"
    b"1AV+sarSuNM3+uwYegENMp7vr5C5Ql0dQqLMA/UwT+lWU+q7KB+HoXyUDzmcDoZx6dcnHFhDV8RSlIduoJFuODr1KTIBnxG8c9U3Y3HHcc0StxKy"
    b"D+wZbLXGRBsjlHvxHi0QDPnuKaZxI14YKyoOKF4COgUVQUK+WK9mDBSRgdUxWLaqjsK0rg2MkxqXl9xExyAQM+DszIij2Vwn1uZiGlYFCbAahE6I"
    b"3BHjM0jaEJg+QBrS//hvQIdluuMnJN0H5zSKWqkKIrjzEB1leWF6YdrDCGnYIHZDD4yrjc0peHYbYmz9xnCvWHkJyAB+cFBQkvJywfUZ2d3QZ9dA"
    b"qWD3SQL/IWgr5TYgOhDDfniwrbPheb/R+Qe7CZR6ZVTJxDyyFYFCgM84yeh5AcpAEh51JK18unoJvogOzC9KvE83fXyzc8qq5g7YW80xBWJ7J2ys"
    b"4MU71I9to2vCwn8Jq4lZz1kt5CS14z7jhVdDkGqqCfbDiTDAZOJzdkX2Mo+deW8YmMwQIrKKD2OpOBZA4Vli4Op0mUg1ZDaaIRabH4jk3tXvZ1Vb"
    b"EhPkLIdMtycW9QiHD2+TPBnvp65s+sO+l2VteJmuKBC1Y6fHktP0yWhP7e5cGU1DwgamoxlWI6yaqRlsShc/vxiiNBQklgeE+L9MxVNUSnCHoZ7x"
    b"RE73ZBBIdnPfFibDz46NByYcPUUAfhf4AJ6chzmPv3sEooxye1XTqHkKx0+O8VzI8bQ7BxeQPn+HvbM3YXBgcNzWuYPmDt5jzrEKybalqHkFM23K"
    b"O3bi0jPsawLAbJI92YAnsvt7h/QyRoGSolGoBKUF2LICPGwKFMzyiP3YYjfY+oKxsdw5kTa2EaN4vOiz4zGMiZdnAxoevqwBgS8M0h2ZGST1gcZj"
    b"2jMfvALPyPJba68NJiBnyzv+7YjUhJNuD5+lvAAng9tZ2WaN0NhkJVWIEp6DQDOV84cn/NWT+gtOXnOu6ijDxauuobfAUz/5xCE74sNrDInwQhmJ"
    b"KNnFiVkj9rpY6ntLRSGN48OuxEuRw2eiOKmnbWaLL4HxbR4ut3OkRbzGozw6Tg9P7gv+fv4jikAugKB00xJwYY5AgK05K46IrG7yF5qjrYrPCnJ/"
    b"V8Q6wucghXCWHOGoOOJk6kRy2EN88e+2zceebseBHPAUO47ZzRhbUJKhT+Uu4yFfoicbbyxrmhHYfXEMsQwiaSL4lg/u7UPHSLGkB1+/MTfntGNe"
    b"zqll9IRJibeJj5/EBTcVTtJwxqI6loQgacEr+oUPiRxHEg3yM+wdWTPA0tgyzpFSecI2d5IZ+wouNYKqIJFllPlh55TXbww9I3a/72AtomZfzIjY"
    b"GlD7tAWI1wdX4N1DD7pVvdl+RLgFRD7mTeAW2p1996yC87YYrN7RphtvY0iGMCT7tG6lrM1i7Z0rSOzFZ3icsI5+QlF/eD7UK8oTBVPQUSTFLJGE"
    b"t0WtGj5T0zqjHY+Yy0w2wetB+Y671iiV0raHai5i0osWSNqmU8tjRXflHhJFixDFPdhMGTtT4Hcvljg29Zl5VK9kiSsU0jRyCPA+noUwxpjyM/v4"
    b"bMrTenDDcgzpETmm4Xxa204JUSRWs6d3A+2V9C1A/mAPUCD19miUY4lDBJsVlvCFaVZ7NGD4WlkK8gejG1ucOSzslhz4Z7zPrfd89q5xmMOIatBJ"
    b"Coc18BaDgEyTE7pxIdElqx+thj5efwWHG70ncedRY+vJaM8fRfupYW1nxqcy3kYSJ8+NlbLYB9lCmH2unt+cjmKTBiVaP1gb25ZLbGyiJ18psE8S"
    b"hOxblSYD+lKGlXHKdwiK7yaCWfeWAGqF/qC0bvgfw/qw9492zAWJaIeQPS+EseWFML9LqtB31xsp7200J3y+p3MFoaohMexa8ZV5EoytvQ959/L0"
    b"4SXH02Xp2NoD36GdgIUyQccTnmWZKOs1aSMv30wssWeAxKjfO4ZkJQk4tlTZ72ZZnqRvoD3WZy25J311a74eW33kg1PnGGcUPLdJzQZWn65dW6vc"
    b"Fq60IikX32Pujrl0T+/Hq8IEq2Z7SkzY02DHGSge8uq1aS5ee9owOs4o8XCLvWSQabuMJUUT+Ae8oYoy6mmnaPDMScUMRuF9INz63Ul6VcwWYMPP"
    b"nskypLXPkcvCYEGNbHdlerJHcdywuTqmqcYQKMExJ41RZupm6wv5kIi7QNrIcluTLErQtb+jjF2n//l92Mqp51JQyawuL9FAvKosHaH0KM2MohxK"
    b"wCHVXputGn/lvoHDfMIK0y6EGC8aQfmqNnB8RrKgESW1iWsGi2tS0Z3jeeprst7OKm4tyjKYX3bl7vji8mNfKZM8/FjK1P0sNlUw/EC+E1FdhAyx"
    b"HwzPRFl3O7Mewl0VNqKwRebqg9tmNa2tGB7FIaOp1ziUNoqNMm6CtY/sk8QH587ia2jCvVXs6M+2fWQd/nBUIW6fM9j6vBFGOxPZGNeYYeR8wAy8"
    b"Im94LQx0xvEEPbdGnVFiHKAwtLbdc2GOZIW/OfjMrWStvElT+jo5ydPLPmauP+caWVlbRlDOLHnKaPtumcgO6WXP3jXhj78mP5hA5BMfnthVekVy"
    b"sLa15uqRFeTlMLv2I05m/MR+BU28Y22sikvbBhlJkzAYIWZmiTri7q9JScIKyOUY62rQMAuMwKVBocioe3zzvywEILJzxMQm9lIoA+mBpAFbdJS0"
    b"IgBIwpgJuI/EW7F8FFvYkhxFMdqHiNFouKHuhI1U0iNfg0mcJoHEWY8kkASGw8jAMl0fK5/QZQij76zLCsVUjVSZTdmwaCQP7KQYghxzuJdzvF55"
    b"sMbKg/SMaBMbAh2EwYtjq0X2vk23+8Jnj2k7IwTuQLQ9lRGpWhvzfKdUZltaj126P5f18uTBhsfTsMEzuyjuusgHIvhAgF88eOznvG6j7dEzomHD"
    b"7Mty8+kOHMH+lMUvzzdwGhV04qkWVojasRQxrNNMGibk4NkaB3jNpqzBL8xTg50GCpPPTscrQkeY1yNj0WW0xrz5MW4IK4e0AbsFwU29jvUenafK"
    b"ntAeR1vIgIg6zUQ9da5SbuMPL5xTssZswRgiWBlTINm0IEk/NuOOdrM4ZZyDIKEo49TO6TmmmHWAxH0g5+QcofvMF2PLkGBO89e9DglRxh6y+zAT"
    b"LrcfAcH0c0zot5MGUSPkcIW7Cyuv3GEzmSiKP60A7FIv5qEQEKqTHoqNIuX29iztapcge2XEhrZ2TVzBLqdQfjr8w4RZR3wImOjEaz8GMVyzdHC/"
    b"69BClD3NuIxGPZQt46Fs454ZlynaQ4EjP/NR5x/sdGrD1qOVtOGYdALnybntBtumOVbxMScRUriZh3hgY0Q82B3VZ5KzkTjwnUoI119XpHrI9Gxh"
    b"HiEib1xsaWMkPB5pd0lfHSMZkeiRWe11GFudK1u+NLLxXQdMGCwrLNHv6CbqGgpXNLjV6RQ9MThz5UjWRvnnLmf2xFnCY+CT305SR+VfEqu4sRSc"
    b"cMY84TSklL0i61HxSxyjSS+XjppxV82jxPjOWfrHtzAdnagXts58HmIGJ4ZdmWRqFxCxk7iYCv6po7sn87/Ms0yuw2zHuDP28uyXQ8SJrHUd9nHt"
    b"CzC0yVoCTD5oMnHQyjINnuYskfX0Tggh1HRyBspNJI7GXruIVDjmUe+IHZvfSXuki7Ne6eLxuD2zya3E3EmURBXyeJfTFLOGtnju0KZt2XCc0CnB"
    b"bX5WgrILwVOysKxwc/8P7I0r23NIUVHWwKWZi2l9w8jHJ0suGe+YFSYND3EZZVNYXLr1/8mcEBv9XiIUITJqIPJECTgUPF50V9KMfU08vj+FcebE"
    b"qTM3x7Ca8MFK+s6PDBVHau3EtjR5m7LsxqdDDUdLzq4ZYm4bkBgvptFADByb+WHGx1z8HSNK9GWbM2bzj+2pTV7ZR0akL2Uz3zTXNwKft13mhdxY"
    b"1BO5SY8oQ9xmBcc9UEdMF3PKrkXHq+Rh8QMNPj5/6tiMI0Eln/s0r3EBi32iGDkugxVh81TDkBsnXBXsEyIyxjuJjeD5Ga+dOdqpzhWKuQy+5DGk"
    b"eYwwuUWbvYFjKZeAb6AEEKX8eizwIRCoJOMJvV48/DD4w8vLkTBRVAE92Q4zkMiW896VK3fyHJIGtmtZrFGhPzQYDiCAVCE7Yg9vfF5p/Pa6IY5H"
    b"wVES2j5Jxiqad+Jcud7vhJ3+eNq771LUzk0ZfdSEQSMn1cyoDNpyPtE3Hojv4uGVQ5xmUjua2ON+N5y84TTPTp7PBT924er76WFdZa8a1JUd7gbc"
    b"OVxB5fZP4OSJ0xHeCLXhzxaMyeCQJ67y3XHjRR1XT1HZM6dJH06Dw0eE2vOEyXg2mB/fvIn80JcFOvIpE58+E3zWQR3fmNORSvcZPljQZ+AJXcAl"
    b"AFXufVjEhn0/jNiub3kpm8J7Q9lsbjO93NdSuG9EirEoiQUgJ9YjevLOJH+0aplH2rz2jK32rzncbsvaYVDu5PeUnn6Ewmdwt8f1Cc9Ep7ywaLvo"
    b"itjg1kRdhukzbq3LiadP7eCYV8Q8Tnk58YnUU1BgW/zK5ZJHzdoO88H4yNg/eq8uNnFPAxqmPfxEgtVzRqsDGV7bBzHKAxms55YEMc49keE1Nfd3"
    b"jwWnbVE2bEIAi38J1q/Aga4cC7Y7raKpJ5IFHu0NfN6WfcLIvfdhonI0mDHHeBY5vYFuPMKs/qp7PpxBRstWNS92IT2F3Nb86f531Cu5Gom7hgzC"
    b"TRIBYt43UZGe9XG+yRrMBYwcHzmw60OIB92LLUpZ8ZF7Mn2cCqTjA4kuaEgQIpE5VlTAjUYEoXX6PBRC/4RUksx1msEtgqAmZ1bJk/tUl3FmCveB"
    b"Umrsx9Idx+wdrfByOprCsrqyuZ37ep5H3NEB4KO3rvPWs4sD0WYwSU1Al8KhjlSckeh9IM/RCO3roOgrTgs0duaZ4/4Q8kLMQ3jRK8cNgtjmWmtI"
    b"wuKYJykw3dKTD65UvJQLWMuqNMrIOfZXzCBmzICynQV+5Vj2g8TmIVT7AtnP671xwXVyyNBjl9l2U+2FEwCSGeaaMv7isIW8apDzPLzKTYG3px+s"
    b"uThue52ge3s9hvTZZ/H0uE9Wcw3uqOeAIMUm+dTECYH3rZmv3EmnQBdo6yXyHDQfoStFPfe4AQG5DdiOt3Gq/dKEoC2/I0iE6sWD+zAPjlq4L4Mg"
    b"HPmdO3/1/Q/fS9chQ0fZPdqT2ya/p6GAP8bz4PfRE5HdD0/x3vcDLSFSt+tgG+gFFnY4mKC4Li0/XDkVOVjmPB4VEeEcYACQMka3KKPe85KT48bt"
    b"U2rh9d16Ud8LtPF0GsSpUo29ZLI6Da2kw+oMPmVRYsFOsy+ELd19O+IY3hGFF8WR2+t8dEi4V4Qe7G7d/2/i9wg+MbXuwDySsb1DLC2fqGGTiYQ0"
    b"wU/Gb7yggRV45VMWIrGokHcLbEEOkYyxUw+GF75GUdSxnWVdXh00InJPnfS3n7H0yk2zbrN90iw17w46OexolJM9ueN9j29e2Oh3ZkjY8xo9zBX3"
    b"Ra7ktlSTNF0x5GPw04qJktDyyT12p3flJVjzsrxH5FeL3NSdJvhilg3eBJj6nrg7m3xc4lulj5mc8ZPUY7v7BrVDjnwap5tmXFN/eogNHBJVQBq7"
    b"PYO/TtITyDlil5/hETfA9XzhU+fLire7jU1A3VQVl+6EO9OQjZ0aso+4QXgbJP8KD7bzZMQojlpGMfZccTXZqK494ENVuI56vMPheCWNq3vZfNC2"
    b"pCVlVBDMCuYDSDfVjN87hrS6kAms5nfN6vnYg3XByklTj8pP7Ue68GOQlbAFKYxW4wQjRgVZc1WwDWVW2WqCs5Jmm5xZSdCsod6E5fUitACvO4if"
    b"JqIg8VoQiG0KGkrdt9xnps0j5i5aO0nANbt9cKchH0fxSdxIkB5sd48ZREE5kxQY78xsW0fk0hTnTqpNVtmAi363czMJ5z70k/c1Wvi65fRZ8EsA"
    b"bSSodRQreYbPn52evQ87crFn+jaC09DfwQMShPAvUhzwj7aZoqvxNO36zLgw/YzENK/PqDMfIUL8iEOuJJXv+gyFXM98u4UkQ7uZri8vI5Htdhve"
    b"RsOKOo0wFEVFoOezd295YaK9e0u69on89ZkYWi+R5aGe+ZDhmFF20D06HsjA/6HB1IfuArr2I8Hg95GA57XffmeUWWpeA3/tx/h1FKOL4M3yd2/R"
    b"LfY+e+z02s+Eadbv46/9NSYRpn10KhxP03Q47sN/UT4o8jFsmPWlwmyVSaBiBqr62HBsw4aTsxD85Y94dk3DF9TzAtqkfHQ0FIWxfFEf+WeRDDOh"
    b"uPFifFqEmHAyBHDAv3EfVEA9R6bwhyDOhcCpwLmxx8Tg/2cGOGjsVBgNCMOHQC3MouGYBDMKx8IxdLkW/Imjb+FoCL9gDIQTPiacCoWT8MiG0OcN"
    b"VJPQg88oNOvgFiHSPIT7CpGOQ3iQWQiNF8JDwwdcEWqFcMsofkmEcAcJmHAKpg6do48bVE3C9UKk1GfUqcYB80kJN/eRvg4ISeQcv2+8A7Qzft94"
    b"T/5Vr/0AAsaiJwZxGstLKIzD8OgPDZOiF1SIBojR49PdogyF8eyJfm2gxgmkLAaUIYCefqZTT3ynE2GWVEnYa5iA1+K+BFBpKswsAFFA6GO02Cix"
    b"jiwdeWCfngZh0BfQU6MZ4JouuwBihv/I30/3ady68opOoxvAdigWivnwf6FYDUiL3cTCzJjyAeHFDQrGf2Y0rPMY5kQRao4TKgxHu/QzEyRXury0"
    b"/rDy8TADAiAVgj9VOgmPQNbwjMsAqkONjsFbPByVEE3CHw7jF8ODZAisjI+SAOiE6wOFPhldPg2nMn+ZllxknwzH7bQA0gamwWBAGHiMATs9gxh8"
    b"Sc2LfAEyzVzwRQg6Z19efqRgn+gXHdf1wUSQQPWhiVB+nylJEWWbSgh/UHeI3BkHuScxSXcTXBTLvKiB4jiS45voM0IA7WG8NNkYEn3AQ4A5Bv2p"
    b"gqZgoO/kM0hE4fGXCB2oh5nRiHuO/PMCqCgC8BK4UQAO0VkS/0H6ha2B0AKBMUvBWgHcvmQVKCIBJIu/LqJAF/Qs9fTYE0XihZf0TS2KcMKZA5MV"
    b"oLEMT81A60iwaDAQM0uksZLFOhZzCAX6LrlJhqMcVCCFIXgqsvb3EDN8BkBRelFYAeVzRJ2wFnBIn7GzBKyoL7mhGed3Q/mwM5D5aWdLFoAeOiiQ"
    b"RkhMgl0Qm4HJUMM8F50lFqGELzp7hr/Bm5Vf5raUz6CQpzsCV1hX1BcYDNYZM1gUaQ+Tw1KI6ywOS5gclnDMj0FkA4tHJ8OxGrIsUBpwEUTNChQ+"
    b"hZT+JpxaUQZOYz6CrxgWyvjN+Iz+m4UTC0BUCMgFHlc0WQyrvdkC90OFnO3RSLMQAc4mAtlw1FCoYaIywyxMhJiRXoajYVw6O0n8zp1YSxIhxi6y"
    b"fMGy5sWNZVmj6MoZlHEofxANSMpJkOQMLyK3XBpGNnZyJIEf7XFpnVugtj7fW7IbZzYG3xsXwweUfWcWm/uhXhb7O7u5L47PfDjyheKV12cTTtJQ"
    b"DXDnfTNVmFyffWnRVcSYFPwNI0EvOIXe7MjIK7SmQQD+9F8//f2nf/30m08///TrT9/C0y8/fev7/JNPv/r8Y3j87ec/RJ989T7yTFBvHlMxsuLO"
    b"fDjyZry9+9GPurlWu9So/+hHFjy2RiTl2mhDXqBJunNXbLSsFqdjIZ/yzJogCXf49P0SMENezsya2KkwJmulWNuX7vrs0/+AWX/7+Q99n76B+f4x"
    b"mj7M95szH/65hGe+kyXjtKWyXC+vz0hA3ShGMTcV/DOMY2Oj+WRFXeuHPYXj6pGZeMzeyLF9kWasFFz3QKZP56IUMtKL2PRhe3ykywStZpK5C6n/"
    b"BWPrx5//9PMffv6zIy6dxS8ghBj+XhghjrGg4ucFJ1q4QWmTJqPZeBp8a6OUlL+zfzQuj/ORDMeXgDLcBgsqvDIIEaQ54aeCqBfXIy+Kxz8ycvYu"
    b"4vh2bF5F6Dt7V+8jOg21b1ql27u2WTeCIDdm4ZyfGS8FYGf0u09//ekbRKLAy7/59A8nfAzIo9+5xNBa1n04Jd5YVFRw9u7ff/xXXmM7X2xgWJme"
    b"Zz4gflhvFExxU8b/A5D8+vOfAQEAGfg+/coOK7CVbYIGKTo6J/CR547h+mDpQYquz0x/yJF1ZghMJ1W/sNBGR46FfvfpbwFMAPnTPyGwP/+ZD15d"
    b"kvPzz7zWnWAUAy8bcDvQa+f2V02+LmxdM7e8tt976mZPL80dz/vzn7p0xec/fQkBCPZnZm+jL/ujjdBI1vaRpTVyksz6bGy/uSjPwRZn3pxk2xAk"
    b"wOKCtlEALzgwfn0Wom0dQBe4mnO4v7OjxPfplz6sR34MqPrlp186WkP7sSJhZnmHniycGW6PqxALU3chTuhyF5KMrtNSvBvoLsYpM0itWrA4QdRx"
    b"MPKtrsKfmaVklB1xQ7WxgggM2p65JJ6K7AtA/L8gLYoIyFp2fXYyhL0fn3kZ+xk2WZ7Q9LgSujjerGZHvEVaTvvBOMNz9s4X8b3YK3ZZ3oHc+ubT"
    b"P3/69bHH7zwL66b5V0zFVvfT33z6xgfM99e2oV89ppUe+4oxbXU//dWn33z+CRDuTz/9FrH5dxjawLG5YW2DxaC7HxHp9yI4jupu1voNMNIfgrD9"
    b"MRa9hjz67aff+D79AnP5tz4smX77+adINCEE/sI5o0//7OJHmDIWD66G333mZuqZbeaEtcgcDFwjNwNtPLwCEQZj4ln/BOnwzz8jJroTNvhLxU94"
    b"z8AJKE4kR+IMHf1APK6TLQVbnQgWYY4iu5GEthaJRDQeieH5giZR5jYlQhwRqwu084+teOJSuDSeiQcMtKCre5cKM8fHWunnGCvA8wYdGGQBqwui"
    b"4Kc2NDktqKcNqmMmgU0LtPArsWysHBGXUnDS6d9iQJDB+1Mi+pCi/C2A+RPzxWGZnTgPDuWDv5HDbTjRAPtc+Iib8W3DSWthIcrHLSBSwu1cJbKy"
    b"JTtG5hLaxfUxUcI29Tvy7uVxeBqIhkK2CjhN5C1P2jrXQwawvTqQ91+d+PnWwzQktio+CVQ69mJZHI4jQm76caGapEllgCuMT+b9DEdv+1lKx1ri"
    b"1CswgCBugZdd5PRlHUP48NWg7oFwHMrbTbSoGI1sn5Apk61UsDP3guEFctlcbyPItcJP6KqlYzQDnZA6c/hQzsP8rwlnuH09K2h6nJqn6Wdka1h8"
    b"iA+LmJQjbqBoqUiiJW05XVmI4yMMRxlkdvTO4FJDXCAF4PJJ/v3H/+MopayVHakCN8eL4cEDv2O4wjh0ZkVnJHg0Dw9ZVjjmiH8xnA0s75DC+nso"
    b"/gaKkGr71pOc3CgnoW9v95qsN9qBNqJg7968Mab3lgQ6DOrG1655xMKML0XQRUTJ2ZbQupXOZSkeL6Ez1Z84lU+Qe9oTTvU/8/Lpz4h6+AWsJlne"
    b"fwQz4FtTeeJAwIyxz8SC91Vofg+uNPPu7dLeQ9ukT0sKOW6mQ3SADeu3a8v0PmZlmuoOvaOaawn1bjr5oulAmcBi/jqKcej4GSyhJT17Sst62B5A"
    b"dwtR0yzbHaZsM4ac3Vh06+zHEIALUfdE6O9EniYVRsisnPRoC7Z5hmeNj98jVb7I585A5NN4fiZ8ZlAesnB8n/+YRCNRpOR3ip69go8MlvDA1xOx"
    b"UMwGJ5L6eITGpSuMq/MIfRzfnggZPbN6hIMdsdHjYRt71Ber39dYLyfU5SAvkqPnARz58L0LuxeXyDXup/8GK/JP4OHg+BpSYnYBZcswJFLorXFr"
    b"uW0IBLwhqUzR+WMzxIV9j18ChMb3t0tVsHVsmvNQindXcNdPz+RZcUQEx3LfMhDuDF59+msA6bdu5+/nAN9fvCigHCzn6tbBdC6G8ZY3JIsra4/8"
    b"28mCfL4zwjX/XxGFY1Tk1SJ1haN08M9PcRgGdBhw7y/RahL6eEpZ2WMpPmj8jyjW91NMCd/Yw55hH6EWMJ1+/fnPP/8JkvA4LAiV/zcYEDX4OTz/"
    b"Obz9Elxv6PNbUgwyDQWEUXgMFAy0/FejrRFdhDYncH/+8zDWonZUmBmJgAe8BO/e4rRBY41Rwp9y5sPeD1gHO9C1iGN8CNUmxmqotc84BP3O9+nv"
    b"XgH724gx2ItjyiheezIcDPM3RhD1iY5ti054zcrcfJZ7kPWjCS2j9gkH/aVpymDeye3GgoStXEe0zD4eynw8e4YSj+ma1gJgjf/t5/8ISPvV558Y"
    b"qDEI9Ba0lLg784FvKgnyFMVI6Djq34FOZHo427XRVUtnJCMUrTYuROeSnV1Rp1391affOLvK4Y3B79CROennheZfYkF5wiB4RxX++ieyi2qJ0Hef"
    b"/g/wcjH5/9II7qAwxs9wMAvxAcgjFO35JujD78gl+ccjh3xDqAWFs1CkA9gQBYn+iBipn//C4Px/JivsAx5Crf8Vhcl+62ZXJENRdP9Xr+NaGOqv"
    b"oPHPUBTtiRmjj2jGeGZ/hMcDaD7/ke8mXQsZQZpvAWyyu4yn9ysyFyOARwZEkP4TnjLGDaAKxVMAVjQU0lAYTJjTv/3PT3/jEhQ/M4NB/4BR8i/w"
    b"HwEBev0G9/yrf/s1ic2joB+8/9oSQJ//E1T5Bzwc3vRAnsOvwT2EYV6xyKjbXyBEo45/gSXbL60dEwQAeiSgQlHYMN4NrfnGUNnHLGGXv2sz9n8H"
    b"1cqjm0vquO8TyfBf7URmV4NPKFRswwn6E7397SmVPadYiYxDCe3aE+Ya4UFyTfC7SAQf2MEXUIs6uovNR8JXmnGIR9qHoYYIzEriPD5Flva+hQiu"
    b"harh0yfjGSdPBc1od6csw28ma5nsJqHwX0FQFij6eI5csiJOvQkaB2qMN7ITbbzgg37kGR2vhJoAGi68roEEDZPrn+y1gig8Z/vm6Dx0HPXiyuxu"
    b"yU0Fe4tjnZAdlgt83OhYkXZ17ahrdS7IONhwDS3e0V99hcZ6R331FYb4XdKqhnLbr42678kQonyOa4XooDWm9YVJkkLsBpF6PwzH2YuL02I0ZASB"
    b"fnFxcUnBiKqgr1XZh47hBNHHIBoc4RDW99KEgQyNU+6poFH4ePXm8bianK5z49ndMaKKlzSIFjlIzo9tRfm4aLKiLK/PL67fPUA3PnFy/gV8/vjx"
    b"C9QI/kHN4B/cEP6Fb+FbcnAoh046G0UtfAyjMdIEdSOoHz8i7lAmmLDCwDRGixtuCTMUvri+9pvQ+i+MWSMwLKyjPc1rBECYHMPMScIC/gniEC35"
    b"sFoL6r5tnvr14y/+C0yk1/gF1hL9E8ZegzEz1C9AjCp5j4sOXl2fb4KwlIheASvWEqMia5nREm0uEDVJgu6bXjs4iAri/y6C6FjetbyWAO8i2Fr6"
    b"NRVEvH4NlIPurW/gc8zwBt1Yq6ft5fE5Wh0fhngaNtb440eMTCImDOCvUC0DcpIMdk2OjmEMWZwOwEzRFC6C5OT0tY0UjXY/nIYJnUVwzR/SFHUR"
    b"gb+CxKg7bXBxZUBIuoQlPc7o4gFTSxgf7ghbP/h07bf9sLU/QBoG/Mvdhf/Khg5S/mh0j8eH3hHeLh5MekrruiqCdBXO/Y5gvz/Yhg/ylDSD9Xm2"
    b"ATpY5g+ezs2Gg4Df9wP/xRVeNdwG4Hq0r5auLM+F43KhFf/48RyITwgb5+tK/BeYBlxF16hqWOQvTtcSVIPx8cqiIDITtM29EWyTcZz+9FuLQkiF"
    b"05x899VX3uXnGArSP96JPP185Zz2AmqhL2TiBOoZoZKxIErniMHCU0HPILQCZDcS2sxpAa+eX4RnhtQG1F3PAvGgqigLwtNjXM0Q2/A5RDN4RmQV"
    b"CTVBI/iDyMaPv7l476SfoI0XTEWGh7SQdeQxMh0fWVWDeAy9jNQyKQCpUsK7YMC3Ti42ePuKdPIs6QF9+YN+yv8ChWKSfrkaIWQ/hWnVRk6PFvKM"
    b"WeANHtc0qCs7txpJt9MwkucEyy9PxGA6GycReXNxYeGEiDUXGWngg/JrCdERWgciJC8MWYnUiiqAmNf0tAw2GGqRR0eVz7GyMiXqlUWLjxeOvpHW"
    b"IWc9z2X0w01oCNtKO0WkITdRRUtaGjA/2ntFrHannBMCGxCwCc9/YUpQk58JV+yvjbohjManeAII7soO8fk+RJbgh1gSTFRyMPXihxi0iDXWo6m5"
    b"lJF2DZ6371QZn5tYxrYPKEDXWp5eFwCkhEUJRhHH81jRV8H2FGTozm9WQugJPizBSgYD9BIxyOPFFcARVsjImBedJVgjO4uwLr5CYJ+ORA53wkjG"
    b"DE5Ge0Oo+7SlIWjRrpU/KAC5GLwuGGeGQf5SHz8KYVG7Jfb99TVhjo8fEcLNNbRo68opJ05E9v5aCL92oU0t/Kyqdilk21AmLVzv3xm68quv9m+N"
    b"xwChmvekb6AiUnwRIeXQPX1xGWZxd6COVHxbTVaYcGtJNyUeTr8+fzA+EhPyiHAfWPn7B2/D7tym4S4exyjeff4j0NoYW1gYYX32IPKXtppBc0aP"
    b"XqLGqeEwZRpMaGEci5WXiQGpTkIMsJioD4dGvj5q5JP+X9H5eglkCotr4PDJemMU2JdeqCspmm7Vx5g1G3jzyUhaq/4gEotEcz0D7lzYnzCF3ciE"
    b"SeuqVBH26JGTdOMJlCsHj07ZxunXLuqFUZbXMcpGrUiiXj+k0RZXZ3nJoR+eEpZB/J4FOKAkgEtuwd8hFaZh7PugArOGUVQEHQ9OT07mLzFTBP0+"
    b"P/oMK6XNxAmC9X2IvqQR86AGj18LYZjvB1PRG04JBglcEBJz8F88eDDCifZ4fJ7EtjMBrapBXE8g9AshzAuSzg2caMRIMz6hWCnARr+n45fOIuY9"
    b"mdQl7caulxwJmEP9EGPXUmkAHGoD4s9Z//VIOMpgLC8xUo5i0nCqjALklr7xo806Dfh5rIPF9oYAXsvdpa8fjMMTlzxIHOTfhc0Hw99Dl8GAOaqj"
    b"S6K7pC74qKSHu9JdNXftf+2BDr/Zjpy5uH7NkGl8TsNs2C4V6td4VHAK/v3Hf+XzB9AszFuSrUIygNmqUqpnrx9IivXl157gglAj3/1B6kOQnAJF"
    b"Vf8SZ1P9CdoT+PznUIl88QfpD0EjaRLVskXVbbOG6kYdf5D5EDSvVYX6/xnFIT//FCV9fP4zBApUVeb+YPRDEJ+zJH2SPEwjjIdioVALf/YHYx+C"
    b"+GYCwaj6rTvhEKqi7/4g+8FarZtGtdFqXz/IgoJa/V8w/M9xSPEXJvjQ6stkIkGlEv4PwakqCDKq+F9QKBKFd80qLJccJxiooqgonoVRamQq/CPU"
    b"tboaJ5KxmOBHsK5xrb8DxCB0468JKonmcoQPZy+pgoptqJKsS+EbYAwOhxbUtT/4YN0KCnowqAn4cuONqO8v/SMgFz9iAyOupI2vN9fvTD/0Gntv"
    b"7/3+y80FmLP43tXzyNdfvX135v8QmQbH1+/OH/xf+S/9XwEXXwFwb9GzpKPHd+hxih/P0ONqraCXM/8ZvHwZTV35H78ef7iwxhbHyvW5HBxL2rVf"
    b"HPtBH/jtW+f+AHwJ+D1vTXjpzJU/ABRubbJb3ARI0zU0X5gonunHj+gJDB8B/Q4S/x6VXZrIsGHgP3y9+fTzDxERKfSwtpRE/dwfhscFtzwnIVaY"
    b"lWV2Gzx2A3KOC47Qzcpo8N01Hv6cuwjujccRsdR2IGxNZeXbvacvsWJAv+msnqOAjQh+g/jWCu3swmQfJLg3HqCXQMAchr8+330tfvj4kboIne+N"
    b"JzSMFUPCHaEdTCh6NMqoRwNFc1Hmr9Xrd2oYPZmIA5cDlylLQcWujfkBCBDIEH/Du3faV1998YUattKkyauVwfzVVzbc2MqDtiYX7yizd5w8j3r/"
    b"wuz+PeZhz71O/6Wtk48f/Z/+Au26O7KJLULAW0cNPCmwQNQLpGBNCQRD/HdH7zg8DgRtk4akyL7knCTy6P5jIJuHNzb1vUHhQw1TlB+WOfIf/lf+"
    b"IfYYgr8Z4+8/iIR18BqhoblAfr8V4ttfBzZhTRKBCKlg7CK4OL6zwcRFkD++Jy+CksAtr8/3P4jBfCiws39AUxTyHS4+foRCikLFx8gtWOT0V18t"
    b"yN9vr2nmq694/MK/vf46SuPe3jOpSyYZhLcoZfvb8frh60WI/vB+c4ngtkV2kZJA2QfnoqaY1Lm5PmIKFZsqePP+OI0AsJZjlo4ChIZLPygvv2uo"
    b"G0GSXjeU/60uLgTcCD0gUbNBgsY8Deedcf5yqro/YE15A0C/jaDekVR0JBOQG5lfHu1fMZ2bJ3vQpqIrEfc7NLSd6rGjTZRBkJkej+8B//7A16B/"
    b"yY3djQoxmoLjmQI65BIpm7YADYLkaNOlHytslAx/6cfJ8P4gL6qXdBCLZyCHIEnzufSDIvXjIPIlkrCPNhCMG+PONXPZOFW91tC9yppxUfk5MKn5"
    b"jPgUDfrxo8m25hdreaF9GIF0jmUvWLhIgvJA99pWRB6ehr/CaKAIfQbYl/w1sny+RiIP5POHr5kPoWPBCBdc4cTSK9LMkjOoqV3cHyVQcGQTaR8/"
    b"Ei0BFYgcuwgZBSOzwNG/JRhP+j+KzNHx2WyMIiaouf2Ihv8SqZgvuLC9EITCF1+MHEWm8HFWxB7KFX/tLH3nbAoay/n97eikE8oCkScWO0zMNGPC"
    b"xsM59zVZHbCDzCdLQ/E/1MJAXR8/Ao5DgFsUP7OoCJ9i0861oDZTttdHmjKJCm1FelEVoWwUYwZtBL70V19hurq4MkWISfOoX6ztsapDEWiT3h7k"
    b"S9S7qZPXS/J6HMVSMIbZfGFWBb/sybqmMrIqE/vHXf+LzRH2Y7+SBL7pyWyfhkOS0gDK0w3cwDy6MV8F4+l8bAmSE015CY7GOLxegtfxb6CRPdQr"
    b"qQEYCZyPjfDve1L578zcr0+/IZUMTIAlZgMDTFzw4PI4FqQF8XLbqQCxAEadBk65uYZEeqAmFxfGwzWq9DX14T18BhPCby4yKraNBh5XnqBJC04u"
    b"HizpZBNTk/dYUF1OrhyggZsaRnIQW5/OHttIaGnBOeoPCP2aMAB0NX8fwiWX53O0Gg7mJhGEK6Pu3DWYbQBdmU4RMoIiH9xysm5yhk3Ygqg7Ygbt"
    b"oiCsAcN9QXjCQAUJyhtmoXyN+jK8hi8c/AQdXH7xBfqM+lHkC+srrDLepBEk5GqbpTxMSye7NzYUmQuAA3o2dOF0C4DKmMX8GkvqoxZwqlzzNAKO"
    b"zmELF1T+HFQ+qGzwQs6JrP/wNf3hIgAekfVOfcBq/ERvortfEZ1Z45PrWa+dVBUkjMZfYyP5XDWlCli11zZT9T0a0W7/ntgL6LdbEKjnNivYw7gl"
    b"VpEN4iMydJXMXcQzNwbkoSq8nRPggd3MbEPifptHcYytWsPzOp6qopCT5zxlhQZ/91bnrZ5Q0h5Cliuf0vqFkzNnah4uHyk7p6FDAD7HVPjesNzh"
    b"8dJP0uVw/jUyehz2GXIIABokMtQwyu8zJnsq89HESXKhHwmVgDGQH83OPORBJmafAoLSoB4/bm5D/PEIKjqXyzsbGr8YYdl/5nKYML5zFXhmtBs/"
    b"7HPSCfrg6MQo8OrE8Vt1qIXFVLaJkBnYLhPBq+kcFntpSEKQgeEV276eLWEFDK4AtLusWbtx/Y0ZzPmGpLIZVP75Z2hBydSO1k8AxxvwGnl9dMNi"
    b"3t5sGuzYcVCdxtBpK+v4qBtTqBo64unwR0jC2LkaBI9ZBhGApSbRQ6rl5h0TfEcSJ89DpBVKA/V9/t9xLPBf7AcTcWYhyvJ3Bwxxlpr/yi0KzXgt"
    b"gvUOB7aNwJ7ffYzY47oEFEMzgnv+T/83Tvj7e6gOw0PDn/nMYJ/hBZl86Ldifc4xoEsfymB0uu2/QoOYwT63103g+IZg4hsHDfiN2N9TTRAs+OXb"
    b"p6jIbwUFvWOCjyD9TRuQk65NCgfNqcrXmFY4TZGRhXCBpDJKcTNMRyDrT/8ZekFZif9MEkV92A07nrD5iZlGihJMvyVfTRsHp0ai6xxgHmFM1Ech"
    b"bk8otH4J76nzVe5Tmq6jb+j3bHSnmLDHtZZoXyasK53lEm2XacL5hV0qGCe0TkUVzlq3inmBJASirWD01Ss10vzVPuc88C97I6WxAFqyn7QnBW9H"
    b"WBkeVSgW1se7ZvgzmzCABcSjj4zRDaGNzzFhoe0eF3SaOhX04/B/6T56+O0RkCckzsiWRumcsPUr5K7TN9/RRDmyNR6PTOwc0ed7m1yR8TUTBET0"
    b"Layr4sJYy+U7Q2i6U6fN3z1HwpqILyBq9GAKWSur2kAlud0Offr031Dqs5Gw+xsc4zb2OP4juaYBcaPRimzs+c3ztIb+NDOwecmu7BBWEL50lxUE"
    b"w2HB8yckD9oYBMXq/hYd7f78Z6ci55dkIOjqLc+jqzZ4wVpDsvD4Oy6Hajwe9dP/aSSB43MQn371RHtyWZC7fYSXTk7e2JUFOVdY49T5eokNdM3y"
    b"pOAZe51gt7170k6/MH22jKKACpMvTEfV/1YST3iUEK6huS1jinhmduSaMg/tFP3xX/rI2rvJ3OzMEonvjQEsZgSiw2egTDBINXvjS5sQNZuTQz//"
    b"Ysrz1whLZ3/QPZr7RRhdYnzu9BUXyGU9P6aUatckDhb8A7Q1YG21ASUYu2yZfYk/31ygPCz9ya24IL664foPzv1omfwXQW65RG/wD7wYJ3hQgfFI"
    b"ahhn54yKxpv/mPerChNV0GboioPr00zZPzAySckr9GgWoPq2V3xNALwfYScxmC5OeSFZoUty78X11x+ChPjuFJIMahyVRzdfETMmuATbWbj2Swo+"
    b"3+YPCktlPLumcICvJWjQ8bXfHyTHz7LAucSTs7JWZ5wsg8lHLu4Dc1wFnzy8FUY473epgOd3Pl7wwYWiCtcPjxfX74wWYfStJmgaNxXOy+1GPUzi"
    b"6uJkf/6AWoTDYdTo8eKIP6LlccIwhvoL7EBz/B6F2C10EHMWbZnaSx05u2lAt/9r24V4H4C4QI3mYEnOYTbvAD6U2HZDkrmvyb7qxWv6M1TgCx3a"
    b"d29f1S3a4XmhTzTjC3s6L5BuTkI+uCmA0qrK7cMTWKJzTN9YBl0QIWR0aG5Bm+LImdaGwBL4lrI9xpm9BZkZirE3Rycmzk0fe3xtRvkurgi7SHuY"
    b"numiXZOlPr/4+PGLcVhGVQxlApXskz5/MAgXa4kXrxjwB/FIpP5/dymTb/AZFQ/jGTcU0HkGr1H+1ZRkxCT9T0TO+YMGD176T03If8DncPCBnF/Z"
    b"Dcpv/Y8XX2PS/oD2vP7SdhbeiJdhVFi3IriQQVjZYor351D/vT2md3lk6o8f7R8uLq22Btho58w4q3k8LETEM77/B59KsiBHd29945ylYfKewIu5"
    b"8xgWtIcEffgcm3FvHXKYXDFCRzYk1sDntsiXnTrNkJbEI2F8vKUDAHAl74dNA8lvNtpyGhaP0Pg92iMFz4CEydw94SOhxbta9froIRqNMVHbriVx"
    b"LZQK8z6x6bHKJqr98vSz39ajdQ2LnWO+UFEN0fYJa22UJxQ24oV+87oVv10P4F3diye698i9PXZi7K2f9OViexAEaFFEPjgX9iMFna8wPGjz6M61"
    b"JapwmFI3vWr0ZoiSL7A4MlqgdCGjjSlpUFVUfIGTB21zJ3nr5+aVtbDMuMJJOrs9PmZWsuVbP5pBZZG/Qj8WbPWPAqC2znXVC2fm96AfBd5INVsW"
    b"tEnMjzAJE0cXD1DnuXxINBIuKMm6gpT/+QP5CW6/DKaHAEZ40PhFVKvg0ZlRrAq8ym3P0e8q6SgR2bEqSKxfOyPQwaPUDmLVcUXUyJERsC4wDNZj"
    b"XPVouBEqWyNMORjCvSX43iAtQ7sYmRGXthewZPEhQH/AUQcNYNz96BpiHMZbKbhCXdh6fU3z6LDOy8qYwOqhjj1W3rgi0mIWm461pmxte2Jb57nx"
    b"9dnXxn1nHqN7kzTaS/C/2PHX1lVo7o4frN0BG+jGZgbZqbiCD6eyBn1B80YGjmcFFFBAn7/66v8t7Vh22zaC93yFnYMpwjJTX0VTRVvk0EORAkWB"
    b"FoIOkqm6bEVKkJQEgaJTj/2GHvoBBQq06OuQb0j+qPPYnZ1dLinZPhgWyeU+ZmfnPUNyiNxwYAs0p9arLYZRwILjRIhWNaQXxx99nEilN2A52K+5"
    b"oJGZ47QnH/hekgdGCiDdhl+RWnnJaJDEq+iR3dOT3jjO9wyQk8q2waJNjBTQUx+7qU6bey6CMMknxCWk8FuA4+jSscEAsFy/gC1X042b3kf6eKrI"
    b"ml8k0bYV9cjGTf9N46rkqB+sb+IBlhN229LXv2gA8OfKmwPdI8iQ7lvZxSoxaQ8UWKz5g9Kb/+6UE3PdLYO2v1MOZMIkZOwGZheUyHPJ324oGsVS"
    b"3zTU/1SGiOMQOUvRuVIlbWrLA8jWvBjPIxHFt8sKYygp1wVmaGVxy5Q9zTDX7tN5QNtwnsRikGWlrMrdmwg9bJLOBzv3Dn5sSszFOodYxEcQ4WVh"
    b"TE2Kam0mxkMHCwlEGpGHgH87bYtaSUc1l+tBcW79EnANswUYA8bXaTta+tC7CEq+ftgqZPIUQN4xuWMLE2e1d3/oxmN/XRrgFSN679Lq1UtgrZJS"
    b"QBC0YAJJtL2iTHyVMO17wrGcL+P4gHH2vQM9Dl8iwfFdkPYBiGGLUdCnKVwGapDZS7sZhedZDYY5YWdohlXzGKwDCHSss3dkL8nkEfiuM1BUWko0"
    b"GaUqC2+G2MmA8j+Qe5wl+KK5eI6JNXygeXi4CSuNpUAQOm8W68VsF6e8eoMfsKtuK3PJklIBVi7iJuewZROt1JSktbSjS2SNkmGTpNXlJUeGtJ5/"
    b"DSejurpqP8VMG3gEPK/16HlT4hMVoXV1za1OOCsUDKQqOkg+fTX0OkzTKZInwx4A0+KKcT9D0mbWc3XhND3PUodWBi5wNcCRq7s74J17sdyaO3mZ"
    b"YeTaF6tyhj2o94HEl8vFZ4jIA1CAxfjL8gX3AgTR/hSjQSp3+hRNuw/ns/XaFgEAoOjvAxC77u7Bs0HDxCfGbK6M5kMSbdekrEyF95cAyzIKa1hq"
    b"MlTrTgE6XRKFKUV2P6GiZMIwQKWs7BcOTNhQ0Zl3rpk7JvtdXEiG3zc3sww/ukp0hu+MZxl9ZdXd+hYa7VZrdQPa8HdU01QmehB8tebUY0gaWmI9"
    b"roaGV7QS0k6RIcySIYtg94jB9MItc+c4+Spq1X1MzCHrSOh+8Ex0gV/OLEFPhSt9Ks3LWh5jbXzbwb2NmZdJdvb+N1QLg686nJH+9JctrW6svx9+"
    b"ZluqohP2BLndJvsl7VXABSKHAI+qpm51tTuKLgFyKLyASwNPa6kJ2OO2sM857N9N1aBuPn+5fWNWwoo7uofs0oZ7ckqhM/UQUE7WKT+hyHR0SgA/"
    b"c2l0dBewlH+Qn0EqVQZ7yEliE9sWowXzo5oKfXK2RVVOMAI5lYS6IEsKD5yS8RTdHaZkp4fEL+Y/wBwyaLepQALnSfPZGkyAab2aUt5VX/Vj7teE"
    b"JvDoT5PLqpTcLInTewUwUIkU7gZVayieXl1tX4/w7jXeHd9U45tnlauBqty1ebiiE6jpPCKgcc8+7Elgw+pABjbrzWq3wpUjDXrxuvlyg2lOuzfZ"
    b"7Qw2jiE2DODvlEaLM0GD3EczQEH/hqG68vGrY2dJnWOfA+ouUg/R6YBwMQm2S+Bvsb/CCovQJdpm0S3vmmvDFtFoA/vxKf3c5jHLgbVKgXYXgqzC"
    b"tUUH5IIUB3LJBNVWHm3R/u7Ko0nrzZbNk7CVDc1e4dZglJLNgq4ZlWxtNTJOR9csYvsp6SpX8ktIgI17CB6sxO9OeKvfIQarEEM900SeqYO81Ska"
    b"WZLd8uulTFm5meIBCqi9uGteh/ZsVfYx5CgLESx1tD46IWvmPK1DZaXbMysRU6C191iWsr2dweE6HLptUaC+z2dxGb9V24MEO6nkgWodEynO2Tvv"
    b"omEAupjKxzPEGhB2hpg1ygRxUg3RNTg9W313NkmwNg/scoJBVw1eNHi1xT+8AkhOhU1I4gzQdVnxLVCJ3cKEu4CmmDgrPbLHIsECgSCx4Jj4ZNWo"
    b"tReydL1aBYie1XFZlf2ivFuMqstrdEnh2aF6hAjzNSLqQNeXaciJq8sAw5Hgy89Rwd0Wk0TKnSIoTAlT/olK41RCSKgMKaJOU0aV5QlVj3XFY6cj"
    b"G06eZlR0SNNk10z80LbqbVHTXcJLcythEiGlZZWkaZtQnIOt8xiQGdsGpMxIwUc0kv9KNTz/lA/1mGi5d0FR0SQ/tNbwKZ6Zebp36LZYIqI1MaWK"
    b"93xozX/oWbF8YQ5dN2WPFdKBLM3jDU2REsSwuFHknPzwUlxTsSVDSbyHlp74b6waoiKFI2jecw5a0MV9o++ETYycozZQv7NXoCbrgj0Q0n64R6wZ"
    b"MeoM14TPI0Z9g9wGCYdbxG/ziHHdPoHDY+6TtYTvwiHDE2AiryKGVI7D0vJXjWVBgFsTxGupqlgj6V6RqJW4UkTQps5I3KT8aJI29nQzCEmxx2S1"
    b"LNmbbrzqOauSRU3/cqtHuoy9UNPcWJtWVMHErCPu3w6UK98XF1TjOLc6o//asgZzMBEyHL3ivjkZnMg641hZOpEY/fLf+9/hHLInTb1K35vse/dd"
    b"4Bf68JNxx0Fv/lcqk9wGIXZ4e5H5AdJbk43aAGaPb9+qW8Ij9wb8k6kADj07Vpu/XYKIikVZFAxZiPEMkgfivKZ/x3cPAX5I7Rt1HjjyIG8T5QkX"
    b"gbTEb6qMmbSLmgTnHrOEF5lX1hmfpGGd0bGB/3BIIuyRCBqwGs1aJtUUiA7+5JOEaejmGjH6RbN8A3vJ4vJBE3is5d3ac/x+dC68DEsOt5qYo0jI"
    b"h0cPQEKSYRMa/zyYboQGnTSF6I48N/JTe1tOmnE4JZYoETWgzz6Bv85WP7LpxJf7KXdjlMS+PdZu+Y9ESOlRSHPl/pNR50x5bWRFLJOLCwVxa51o"
    b"QZsHMCTOmJJY7hQxO1f6Ty01nI4Ip4ZKYuUFE9icP7l5Zioxwy/6oNzNs+939XL85H+Tos7j"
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
        api(self.sh,'SHCreateMemStream',P,P,U32)
        if hasattr(u,'SetThreadDpiAwarenessContext'):api(u,'SetThreadDpiAwarenessContext',P,P)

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
        self.events=queue.Queue();self.html=web_document();self.hwnd=self.web=self.env=self.ctrl=None
        self.handlers=[];self.closed=False;self.ready=False;self.thread=None;self.phase='boot'
        self.error=None;self.pending=None;self.report='';self.notice='';self.numbering=[];self.job='';self.region_size=None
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
        self.job=kind;self.phase='loading' if kind=='scan' else 'applying'
        self.send(dict(type='state',phase=self.phase))
        def execute():
            try: self.events.put((kind,fn(),None))
            except Exception as e:self.events.put((kind,None,(str(e),traceback.format_exc())))
            # The STA drains the queue on its own timer. No worker calls a window or NX.
        self.thread=threading.Thread(target=execute,name='NX updater '+kind,daemon=False);self.thread.start()

    def finish_job(self,kind,data,err):
        self.job=''
        if kind=='number':
            if err:
                self.phase='number';self.send(dict(type='numberError',message=err[0]));self.report=window_title('Настройка нумерации')+'\n'+err[1]
            else:
                self.outcome+='\nДанные нумерации настроены.';self.number_done()
            return
        if err:
            self.phase='error';self.send(dict(type='state',phase='error'))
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
            x,y,width,height=self.anchor
            self.a.MoveWindow(self.hwnd,x,y,width,height,1)
            if self.owner and self.a.IsWindowEnabled(self.owner):self.a.EnableWindow(self.owner,0);self.blocked=True
            self.a.SetForegroundWindow(self.hwnd)
            if self.ctrl:checked(com(self.ctrl,12,I,[I],0))
            self.start_job('scan',self.session.refresh);return
        if not self.ready:return
        if cmd=='scan' and self.phase=='error':self.start_job('scan',self.session.refresh)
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
        elif cmd=='close' and self.job not in ('apply','number'):self.closed=True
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
        if self.ctrl:checked(com(self.ctrl,6,I,[self.a.W.RECT],rect))
        if self.ctrl:checked(com(self.ctrl,23,I,[]))

    def run(self):
        a=self.a
        def proc(hwnd,msg,w,l):
            try:
                if msg==0x10:
                    if self.job not in ('apply','number'):self.closed=True
                    return 0
                if msg==0x02:self.closed=True;return 0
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
            self.anchor=(x,y,width,height)
            self.hwnd=a.CreateWindowExW(0,wc.name,window_title(),0x86040000,a.GetSystemMetrics(76)-width-64,work.top,width,height,self.owner,None,wc.instance,None)
            if not self.hwnd:raise ctypes.WinError(ctypes.get_last_error())
            self.fit();a.ShowWindow(self.hwnd,4)
            if not a.SetTimer(self.hwnd,1,80,None):raise ctypes.WinError(ctypes.get_last_error())
            self.start_web();msg=a.MSG()
            while not self.closed and not self.error:
                code=a.GetMessageW(ctypes.byref(msg),None,0,0)
                if code==-1:raise ctypes.WinError(ctypes.get_last_error())
                if not code:a.PostQuitMessage(msg.wParam);break
                a.TranslateMessage(ctypes.byref(msg));a.DispatchMessageW(ctypes.byref(msg))
                while not self.closed and not self.error and not self.commands.empty():self.command(self.commands.get_nowait())
                while not self.closed and not self.error and not self.events.empty():self.finish_job(*self.events.get_nowait())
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
            # Scan reloads the INI. An inaccessible/malformed configuration gets a retry in the HTML window.
            try:cleanup_stages(load_settings(__file__))
            except (ValueError,OSError):pass
            pending=run_window()
            if pending is not None:commit_jobs([pending])
    except Exception as exc:
        if os.name!='nt':raise
        ctypes.windll.user32.MessageBoxW(None,str(exc)+'\n\n'+traceback.format_exc(),window_title('Ошибка'),0x10)

if __name__=='__main__':main()
