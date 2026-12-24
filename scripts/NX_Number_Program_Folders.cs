// Нумерация папок программ — Siemens NX / Designcenter.
// SCRIPT_VERSION: V1.08
// Рабочий файл: NX_Number_Program_Folders.cs
// Номера следуют порядку дерева; вставка и удаление сдвигают последующие папки.
// Обрабатываются только O-папки Program Order с операциями непосредственно внутри.
// Зависимости: штатные NXOpen и библиотеки .NET среды NX; Microsoft Excel не нужен.
// Запуск: Tools -> Journal -> Play. Сохраните .prt после успешного выполнения.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Xml;
using NXOpen;
using NXOpen.CAM;
using NXOpenUI;
using Path = System.IO.Path;

public class NX_Number_Program_Folders
{
    public const string SCRIPT_VERSION = "V1.08";
    private static readonly string Title = "Нумерация папок программ — " + SCRIPT_VERSION + " — " + AuthorCaption();
    private const string SettingsFileName = "NX_Numbering_Settings_v1.0.ini";
    private const string RegistryFileName = "NX_Numbering_Register_v1.0.xlsx";
    private const string IdAttribute = "NX_NUM_V1_ID";
    private const string NameAttribute = "NX_NUM_V1_NAME";
    private const string OwnerAttribute = "NX_NUM_V1_OWNER";
    private const string Pending = "Зарезервирован";
    private const string Assigned = "Присвоен";
    private const string Cancelled = "Отменён";
    private const string ReserveNote = "Резерв этого проекта. ";

    public static void Main(string[] args)
    {
        try
        {
            Session session = Session.GetSession();
            string result = Execute(session, session.Parts.Work, GetSettingsPath(session));
            if (!String.IsNullOrEmpty(result))
                UI.GetUI().NXMessageBox.Show(Title, NXMessageBox.DialogType.Information, result);
        }
        catch (Exception ex)
        {
            UI.GetUI().NXMessageBox.Show(Title, NXMessageBox.DialogType.Error, ErrorText(ex));
        }
    }

    private static string AuthorCaption()
    {
        byte[] data = { 63, 17, 83, 62, 221, 251, 241, 211, 234, 134, 164, 174, 153, 148, 215, 42, 89, 95, 10 };
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(data[i] ^ ((0x5D + i * 11) & 0xFF));
        return Encoding.UTF8.GetString(data);
    }

    private static string GetSettingsPath(Session session)
    {
        // NX compiles journals into temporary DLLs; use the original journal path.
        string journal = session.ExecutingJournal;
        if (String.IsNullOrEmpty(journal) || !Path.IsPathRooted(journal))
            throw new Exception("NX не сообщил полный путь к скрипту. Запустите файл .cs через Tools → Journal → Play.");
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(journal)), SettingsFileName);
    }

    // Отдельный метод позволяет проверить алгоритм вне установленного NX.
    public static string Execute(Session session, Part part, string settingsPath)
    {
        return Execute(session, part, settingsPath, ChooseFolder);
    }

    internal static string Execute(Session session, Part part, string settingsPath, Func<string, string> chooseFolder)
    {
        if (part == null || part.CAMSetup == null)
            throw new Exception("Откройте рабочую деталь с CAM-проектом.");
        string projectPath = part.FullPath;
        if (String.IsNullOrEmpty(projectPath) || !Path.IsPathRooted(projectPath) || !File.Exists(projectPath))
            throw new Exception("Сначала сохраните рабочий CAM-проект в файл .prt, затем запустите скрипт снова.");
        projectPath = Path.GetFullPath(projectPath);
        NCGroup root = part.CAMSetup.GetRoot(CAMSetup.View.ProgramOrder);
        if (root == null) throw new Exception("Не найден корень дерева «Порядок программ».");

        List<Folder> folders = new List<Folder>();
        CollectFolders(root, folders, new Dictionary<Tag, bool>());
        int eligible = 0, empty = 0;
        bool marked = false;
        for (int i = 0; i < folders.Count; i++)
        {
            Folder f = folders[i];
            if (f.Id.Length > 0 && SamePath(f.Owner, projectPath)) marked = true;
            if (f.Eligible) eligible++;
            else if (f.OriginalName.StartsWith("O", StringComparison.Ordinal)) empty++;
        }
        string skipped = empty == 0 ? "" : "Пропущено O-папок без собственных операций: " + empty + ".\n";
        // Даже после удаления последней папки нужно сверить уже подключённый реестр.
        // Для пустого дерева не запрашиваем создание новой книги.
        string noTargets = skipped + "В дереве «Порядок программ» нет O-папок с операциями непосредственно внутри.";
        Settings settings = Settings.Prepare(Path.GetFullPath(settingsPath), marked, chooseFolder, eligible != 0);
        if (settings == null) return eligible == 0 ? noTargets : null;
        if (settings.Created && marked)
            return "Создан пустой Excel-реестр для восстановления:\n" + settings.RegistryPath +
                "\n\nВ проекте уже есть отметки нумерации. Папки не изменены. До выдачи новых номеров " +
                "восстановите историю из сохранённых проектов через NX_Recover_Numbering_Register.py.";

        // У нетронутого шаблона нет .lock. Не создаём его только ради проверки
        // пустого дерева. Если возможна очистка, повторяем чтение под блокировкой.
        if (eligible == 0 && !File.Exists(settings.RegistryPath + ".lock"))
        {
            Registry preview = Registry.Load(settings.RegistryPath);
            if (!preview.Records.Exists(delegate(Record r) {
                return r.State == Assigned && SamePath(r.ProjectPath, projectPath) &&
                    !r.Note.StartsWith(ReserveNote, StringComparison.Ordinal);
            })) return noTargets;
        }
        // Отдельная блокировка защищает от двух одновременно запущенных журналов NX.
        FileStream gate;
        try { gate = new FileStream(settings.RegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new Exception("Реестр уже используется другим запуском скрипта. Повторите после его завершения."); }
        using (gate)
        {
            Registry registry = Registry.Load(settings.RegistryPath);
            if (marked && registry.Records.Count == 0)
                throw new Exception("У проекта есть отметки нумерации, но реестр пуст. Подключите прежний реестр " +
                    "или восстановите историю через NX_Recover_Numbering_Register.py. Папки не изменены.");
            List<Record> projectReserve;
            bool deletionDetected;
            List<PlanItem> plan = BuildPlan(part, projectPath, folders, settings, registry,
                out projectReserve, out deletionDetected);
            bool release = deletionDetected && projectReserve.Count > 0;
            if (eligible == 0 && !release) return noTargets;
            int newCount = 0, shiftedCount = 0, renameCount = 0;
            List<Record> newRecords = new List<Record>();
            List<RecordSnapshot> snapshots = new List<RecordSnapshot>();
            for (int i = 0; i < plan.Count; i++)
            {
                PlanItem p = plan[i];
                if (p.IsNewFolder) newCount++;
                else if (p.AssignmentChanged) shiftedCount++;
                if (p.IsNewRecord) newRecords.Add(p.Record);
                else if (p.AssignmentChanged || p.Record.State == Pending)
                    snapshots.Add(new RecordSnapshot(p.Record));
                if (p.Folder.OriginalName != p.Record.Name) renameCount++;
            }
            if (!release)
                for (int i = 0; i < projectReserve.Count; i++)
                    if (!projectReserve[i].Note.StartsWith(ReserveNote, StringComparison.Ordinal))
                        snapshots.Add(new RecordSnapshot(projectReserve[i]));
            string releaseReport = release ? ReleasedNumbers(projectReserve) : "";
            if (newCount == 0 && renameCount == 0 && snapshots.Count == 0)
            {
                if (release)
                {
                    // Удалён конец списка или все папки. Изменений в NX и точки Undo не требуется.
                    registry.RemoveUnused(projectReserve);
                    registry.SaveAtomic();
                    return skipped + releaseReport + "\n\nРеестр:\n" + settings.RegistryPath +
                        "\n\nСохраните CAM-проект (.prt), чтобы зафиксировать удаление папок.";
                }
                return skipped + "Все подходящие папки уже пронумерованы по порядку дерева.\n" +
                    "Сохранено номеров: " + plan.Count.ToString() + ". Новых папок нет.\n" +
                    "Номеров в резерве этого проекта: " + projectReserve.Count.ToString() + ".\n\nРеестр:\n" + settings.RegistryPath;
            }

            // Резервирование на диске ПЕРЕД изменением NX предотвращает повторную
            // выдачу даже при аварийном закрытии NX между двумя сохранениями реестра.
            for (int i = 0; i < newRecords.Count; i++) registry.Append(newRecords[i]);
            if (newRecords.Count > 0) registry.SaveAtomic();

            Session.UndoMarkId undoMark;
            try { undoMark = session.SetUndoMark(Session.MarkVisibility.Visible, Title); }
            catch (Exception ex)
            {
                throw new Exception("NX не создал точку отмены. Папки не изменены. " +
                    "Зарезервированные номера остаются занятыми.\n" + ErrorText(ex));
            }
            bool metadataChanged = false;
            try
            {
                ApplyPlan(part, projectPath, plan);
                metadataChanged = newRecords.Count > 0 || snapshots.Count > 0 || release;
                DateTime assignedAt = DateTime.Now;
                for (int i = 0; i < plan.Count; i++)
                {
                    PlanItem p = plan[i];
                    if (p.IsNewRecord) registry.SetState(p.Record, Assigned, "");
                    else if (p.AssignmentChanged) registry.Reassign(p.Record, p.Folder.OriginalName, assignedAt);
                    else if (p.Record.State == Pending)
                        registry.SetState(p.Record, Assigned, AppendNote(p.Record.Note, "Завершено после прерванного запуска."));
                }
                if (release) registry.RemoveUnused(projectReserve);
                else
                    for (int i = 0; i < projectReserve.Count; i++)
                        registry.ReserveForProject(projectReserve[i], assignedAt);
                if (metadataChanged) registry.SaveAtomic();
            }
            catch (Exception ex)
            {
                bool undone = false;
                string rollback;
                try { session.UndoToMark(undoMark, Title); undone = true; rollback = "Изменения этого запуска в NX отменены."; }
                catch (Exception undoEx) { rollback = "Автоматическая отмена не удалась. Проверьте папки в NX.\n" + ErrorText(undoEx); }
                try
                {
                    // До успешной атомарной замены удаление существует только в памяти.
                    // При отказе записи не сохраняем изменённые строки повторно.
                    if (newRecords.Count > 0)
                    {
                        for (int i = 0; i < snapshots.Count; i++) registry.Restore(snapshots[i]);
                        for (int i = 0; i < newRecords.Count; i++)
                            registry.SetState(newRecords[i], undone ? Cancelled : Pending, ShortText(ErrorText(ex), 500));
                        registry.SaveAtomic();
                    }
                }
                catch (Exception logEx) { rollback += "\nНе удалось обновить состояние в реестре: " + ErrorText(logEx); }
                throw new Exception("Переименование не завершено.\n" + rollback +
                    "\nЗарезервированные номера остаются занятыми и повторно не выдаются.\n\n" + ErrorText(ex));
            }

            StringBuilder message = new StringBuilder();
            message.Append("Готово. Новых папок: ").Append(newCount).Append(".\n");
            message.Append(skipped);
            message.Append("Изменено номеров у прежних папок: ").Append(shiftedCount).Append(".\n");
            message.Append("Прежних папок без смены номера: ").Append(plan.Count - newCount - shiftedCount).Append(".\n");
            if (release) message.Append(releaseReport).Append("\n");
            else message.Append("Номеров в резерве этого проекта: ").Append(projectReserve.Count).Append(".\n");
            int shown = 0;
            for (int i = 0; i < plan.Count; i++) if (plan[i].AssignmentChanged || plan[i].Folder.OriginalName != plan[i].Record.Name)
            {
                if (shown++ < 12) message.Append("\n").Append(plan[i].Folder.OriginalName).Append(" → ").Append(plan[i].Record.Name);
            }
            if (shown > 12) message.Append("\n…");
            message.Append(settings.Created ? "\n\nСоздан Excel-реестр:\n" : "\n\nРеестр:\n").Append(settings.RegistryPath);
            message.Append("\n\nСохраните CAM-проект (.prt), чтобы номера и служебные отметки сохранились после закрытия NX.");
            return message.ToString();
        }
    }

    private static string ReleasedNumbers(List<Record> records)
    {
        StringBuilder text = new StringBuilder("Освобождено номеров в Excel: ");
        text.Append(records.Count).Append(".\n");
        for (int i = 0; i < records.Count && i < 12; i++)
        {
            if (i > 0) text.Append(", ");
            text.Append(records[i].Name);
        }
        if (records.Count > 12) text.Append(", …");
        return text.ToString();
    }

    private sealed class Folder
    {
        public NCGroup Group;
        public string OriginalName, Id, StoredName, Owner;
        public bool Eligible;
    }
    private sealed class PlanItem
    {
        public Folder Folder;
        public Record Record, PreviousRecord;
        public bool IsNewFolder, IsNewRecord, AssignmentChanged;
    }

    private static bool CollectFolders(NCGroup parent, List<Folder> folders, Dictionary<Tag, bool> visited)
    {
        if (visited.ContainsKey(parent.Tag)) throw new Exception("Обнаружен повторный узел в дереве программ.");
        visited.Add(parent.Tag, true);
        CAMObject[] members = parent.GetMembers();
        bool hasDirectOperation = false;
        for (int i = 0; i < members.Length; i++)
        {
            if (members[i] is NXOpen.CAM.Operation) { hasDirectOperation = true; continue; }
            NCGroup group = members[i] as NCGroup;
            if (group == null) continue;
            Folder folder = new Folder();
            folder.Group = group;
            folder.OriginalName = group.Name ?? "";
            folder.Id = Attribute(group, IdAttribute);
            folder.StoredName = Attribute(group, NameAttribute);
            folder.Owner = Attribute(group, OwnerAttribute);
            folders.Add(folder);
            // Обходим подпапки отдельно. Их операции не относятся к родителю.
            bool direct = CollectFolders(group, folders, visited);
            folder.Eligible = direct && folder.OriginalName.StartsWith("O", StringComparison.Ordinal);
        }
        return hasDirectOperation;
    }

    private static string Attribute(NXObject obj, string title)
    {
        if (!obj.HasUserAttribute(title, NXObject.AttributeType.String, -1)) return "";
        return obj.GetStringUserAttribute(title, -1) ?? "";
    }

    private static List<PlanItem> BuildPlan(Part part, string projectPath, List<Folder> folders, Settings settings, Registry registry,
        out List<Record> projectReserve, out bool deletionDetected)
    {
        // Копирование папки в NX копирует и атрибуты. Старую отметку учитываем
        // только один раз, предпочитая папку с точным зарегистрированным именем.
        Dictionary<string, Folder> owners = new Dictionary<string, Folder>(StringComparer.Ordinal);
        Dictionary<string, bool> referencedIds = new Dictionary<string, bool>(StringComparer.Ordinal);
        for (int i = 0; i < folders.Count; i++)
        {
            Folder f = folders[i];
            // Даже переименованная вручную папка не считается удалённой.
            if (f.Id.Length > 0) referencedIds[f.Id] = true;
            if (f.Id.Length == 0 || !SamePath(f.Owner, projectPath)) continue;
            Folder owner;
            if (!owners.TryGetValue(f.Id, out owner) ||
                (f.OriginalName == f.StoredName && owner.OriginalName != owner.StoredName)) owners[f.Id] = f;
        }

        List<PlanItem> plan = new List<PlanItem>();
        List<Record> slots = new List<Record>();
        Dictionary<Tag, bool> targets = new Dictionary<Tag, bool>();
        for (int i = 0; i < folders.Count; i++)
        {
            Folder f = folders[i];
            if (!f.Eligible) continue;
            PlanItem p = new PlanItem(); p.Folder = f;
            Folder owner;
            bool ownMarker = f.Id.Length > 0 && SamePath(f.Owner, projectPath) &&
                owners.TryGetValue(f.Id, out owner) && Object.ReferenceEquals(owner, f);
            if (ownMarker)
            {
                Record r;
                if (!registry.ById.TryGetValue(f.Id, out r))
                    throw new Exception("Папка «" + f.OriginalName + "» уже имеет отметку нумерации, " +
                        "но её записи нет в этом Excel-реестре.\nВосстановите соответствующий рабочий реестр. Папки не изменены.");
                if (r.Name != f.StoredName || !SamePath(r.ProjectPath, projectPath) || r.State == Cancelled)
                    throw new Exception("Отметка папки «" + f.OriginalName + "» не совпадает с реестром. Папки не изменены.");
                p.PreviousRecord = r;
                slots.Add(r);
            }
            else p.IsNewFolder = true;
            targets[f.Group.Tag] = true;
            plan.Add(p);
        }

        // Возвращаем в пул только подтверждённые выдачи ЭТОГО проекта, у которых
        // больше нет папки в полном дереве. Отменённые/прерванные выдачи и чужие
        // проекты не участвуют. Старый резерв сам по себе не означает нового удаления.
        deletionDetected = false;
        Dictionary<string, bool> unavailable = AllCamNames(part, targets);
        for (int i = 0; i < registry.Records.Count; i++)
        {
            Record r = registry.Records[i];
            if (r.State == Assigned && SamePath(r.ProjectPath, projectPath) &&
                !referencedIds.ContainsKey(r.Id) && !unavailable.ContainsKey(r.Name) &&
                r.Name == settings.Prefix + r.Number.ToString(CultureInfo.InvariantCulture))
            {
                if (!r.Note.StartsWith(ReserveNote, StringComparison.Ordinal)) deletionDetected = true;
                slots.Add(r);
            }
        }
        slots.Sort(delegate(Record a, Record b) { return a.Number.CompareTo(b.Number); });
        int existingCount = slots.Count;
        for (int i = 0; i < slots.Count; i++)
        {
            if (unavailable.ContainsKey(slots[i].Name))
                throw new Exception("Нельзя присвоить имя «" + slots[i].Name + "»: оно занято другим CAM-объектом. Папки не изменены.");
            unavailable[slots[i].Name] = true;
        }
        long next = settings.StartNumber;
        for (int i = 0; i < registry.Records.Count; i++)
            if (registry.Records[i].Number >= next) next = (long)registry.Records[i].Number + 1;

        while (slots.Count < plan.Count)
        {
            string name = "";
            while (next <= settings.EndNumber)
            {
                name = settings.Prefix + next.ToString(CultureInfo.InvariantCulture);
                if (!unavailable.ContainsKey(name) && !registry.ByName.ContainsKey(name)) break;
                next++;
            }
            if (next > settings.EndNumber)
                throw new Exception("Недостаточно свободных номеров в диапазоне " + settings.Prefix + settings.StartNumber +
                    "–" + settings.Prefix + settings.EndNumber + ".\nПапки и реестр не изменены. Измените выделенный диапазон в .ini.");
            Record r = new Record();
            r.Name = name; r.Number = (int)next++; r.ProjectName = Path.GetFileNameWithoutExtension(projectPath);
            r.ProjectPath = projectPath; r.When = DateTime.Now;
            r.State = Pending; r.Id = Guid.NewGuid().ToString("N"); r.Note = "";
            slots.Add(r); unavailable[name] = true;
        }
        // ID обозначает запись выданного номера, а не навечно закреплённую папку.
        // При сдвиге вся отметка переносится вместе с номером. Поэтому в XLSX
        // не появляются дубли ID/номеров даже при обмене O1664 и O1665 местами.
        for (int i = 0; i < plan.Count; i++)
        {
            PlanItem p = plan[i]; p.Record = slots[i];
            p.IsNewRecord = i >= existingCount;
            p.AssignmentChanged = !Object.ReferenceEquals(p.PreviousRecord, p.Record);
            if (p.IsNewRecord) p.Record.OldName = p.Folder.OriginalName;
        }
        projectReserve = new List<Record>();
        for (int i = plan.Count; i < existingCount; i++)
            if (slots[i].State == Assigned) projectReserve.Add(slots[i]);
        return plan;
    }

    private static Dictionary<string, bool> AllCamNames(Part part, Dictionary<Tag, bool> excluded)
    {
        Dictionary<string, bool> names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        NCGroup[] groups = part.CAMSetup.CAMGroupCollection.ToArray();
        for (int i = 0; i < groups.Length; i++) if (!excluded.ContainsKey(groups[i].Tag)) names[groups[i].Name] = true;
        NXOpen.CAM.Operation[] operations = part.CAMSetup.CAMOperationCollection.ToArray();
        for (int i = 0; i < operations.Length; i++) names[operations[i].Name] = true;
        return names;
    }

    private static void ApplyPlan(Part part, string projectPath, List<PlanItem> plan)
    {
        Dictionary<string, bool> names = AllCamNames(part, new Dictionary<Tag, bool>());
        for (int i = 0; i < plan.Count; i++) names[plan[i].Record.Name] = true;
        string tempBase = "TMPN" + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
        int serial = 1;
        for (int i = 0; i < plan.Count; i++)
        {
            PlanItem p = plan[i];
            if (p.Folder.OriginalName == p.Record.Name) continue;
            string temp;
            do { temp = tempBase + "_" + (serial++).ToString(CultureInfo.InvariantCulture); } while (names.ContainsKey(temp));
            names[temp] = true; SetName(p.Folder.Group, temp);
        }
        for (int i = 0; i < plan.Count; i++)
        {
            PlanItem p = plan[i];
            if (p.Folder.Group.Name != p.Record.Name) SetName(p.Folder.Group, p.Record.Name);
            if (p.AssignmentChanged)
            {
                p.Folder.Group.SetUserAttribute(IdAttribute, -1, p.Record.Id, Update.Option.Now);
                p.Folder.Group.SetUserAttribute(NameAttribute, -1, p.Record.Name, Update.Option.Now);
                p.Folder.Group.SetUserAttribute(OwnerAttribute, -1, projectPath, Update.Option.Now);
            }
        }
    }

    private static void SetName(NCGroup group, string name)
    {
        string previous = group.Name;
        try
        {
            group.SetName(name);
            if (group.Name != name) throw new Exception("NX вернул другое имя: " + group.Name);
        }
        catch (Exception ex) { throw new Exception("NX не присвоил имя «" + name + "» папке «" + previous + "».\n" + ErrorText(ex)); }
    }

    private static bool SamePath(string a, string b)
    {
        if (String.IsNullOrEmpty(a) || String.IsNullOrEmpty(b)) return false;
        return String.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }
    private static string ShortText(string text, int length) { return text.Length <= length ? text : text.Substring(0, length); }
    private static string AppendNote(string existing, string entry)
    {
        string note = String.IsNullOrEmpty(existing) ? entry : existing + "\n" + entry;
        // Ограничение текста ячейки Excel: оставляем самые свежие события.
        return note.Length <= 32000 ? note : "…\n" + note.Substring(note.Length - 31998);
    }
    private static string ErrorText(Exception ex)
    {
        while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
        return ex.Message;
    }

    // Журнал NX компилируется без прямой ссылки на System.Windows.Forms.
    private static string ChooseFolder(string initial)
    {
        AssemblyName name = new AssemblyName("System.Windows.Forms");
        Type context = typeof(object).Assembly.GetType("System.Runtime.Loader.AssemblyLoadContext", false);
        Assembly forms;
        if (context == null)
            forms = Assembly.Load("System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
        else
        {
            object shared = context.GetProperty("Default").GetValue(null, null);
            forms = (Assembly)context.GetMethod("LoadFromAssemblyName", new Type[] { typeof(AssemblyName) })
                .Invoke(shared, new object[] { name });
        }
        Type type = forms.GetType("System.Windows.Forms.FolderBrowserDialog", true);
        using (IDisposable dialog = (IDisposable)Activator.CreateInstance(type))
        {
            type.GetProperty("Description").SetValue(dialog, Title + " — Выберите папку для Excel-реестра", null);
            PropertyInfo useTitle = type.GetProperty("UseDescriptionForTitle");
            if (useTitle != null && useTitle.CanWrite) useTitle.SetValue(dialog, true, null);
            PropertyInfo selected = type.GetProperty("SelectedPath");
            if (Directory.Exists(initial)) selected.SetValue(dialog, initial, null);
            object result = type.GetMethod("ShowDialog", Type.EmptyTypes).Invoke(dialog, null);
            return result.ToString() == "OK" ? (string)selected.GetValue(dialog, null) : null;
        }
    }

    private sealed class Settings
    {
        public int StartNumber, EndNumber;
        public string Prefix, RegistryPath;
        public bool Created;
        private string original;
        private int valueAt, valueLength;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public static Settings Prepare(string path, bool marked, Func<string, string> chooseFolder, bool allowCreate)
        {
            string directory = Path.GetDirectoryName(path);
            bool first = !File.Exists(path);
            if (first && !allowCreate) return null;
            Settings result = first ? new Settings() : Load(path);
            if (first)
            {
                result.Prefix = "O";
                result.RegistryPath = Path.Combine(directory, RegistryFileName);
                if (File.Exists(result.RegistryPath))
                    throw new Exception("Найден Excel-реестр без файла настроек:\n" + result.RegistryPath +
                        "\nПодключите его в апдейтере и укажите прежний диапазон номеров.");
            }
            else if (File.Exists(result.RegistryPath)) return result;
            if (!allowCreate) return null;

            string question = "Не найден Excel-реестр:\n" + result.RegistryPath + "\n\n" +
                (marked ? "У проекта уже есть номера. Создать пустую книгу для восстановления истории? " +
                          "До восстановления новые номера выдаваться не будут."
                        : "Создать новый реестр в выбранной папке и продолжить нумерацию?" +
                          (first ? "\nУкажите свой свободный диапазон номеров." :
                           "\nДиапазон: " + result.Prefix + result.StartNumber + "–" + result.Prefix + result.EndNumber + ".")) +
                "\n\nЕсли история уже есть, выберите «Нет» и подключите рабочий реестр в апдейтере.";
            if (UI.GetUI().NXMessageBox.Show(Title, NXMessageBox.DialogType.Question, question) != 1) return null;
            if (first && !result.AskRange(marked)) return null;

            string chosen = chooseFolder(Path.GetDirectoryName(result.RegistryPath));
            if (String.IsNullOrWhiteSpace(chosen)) return null;
            if (!Path.IsPathRooted(chosen) || !Directory.Exists(chosen))
                throw new DirectoryNotFoundException("Выбранная папка недоступна:\n" + chosen);
            string target = Path.GetFullPath(Path.Combine(chosen, Path.GetFileName(result.RegistryPath)));
            if (File.Exists(result.RegistryPath) || File.Exists(target) || Directory.Exists(target) ||
                File.Exists(target + ".bak") || File.Exists(target + ".lock"))
                throw new Exception("Найден реестр или следы прежней нумерации. Ничего не заменено. " +
                    "Подключите рабочую книгу через апдейтер или выберите другую папку.\n" + target);

            string filename = SamePath(directory, Path.GetDirectoryName(target)) ? Path.GetFileName(target) : target;
            string updated = first ? "[Numbering]\r\nPrefix=O\r\nStartNumber=" + result.StartNumber +
                    "\r\nEndNumber=" + result.EndNumber + "\r\nRegistryFile=" + filename + "\r\n"
                : SamePath(result.RegistryPath, target) ? result.original
                : result.original.Remove(result.valueAt, result.valueLength).Insert(result.valueAt, filename);
            result.CreateRegistry(path, target, updated);
            result.RegistryPath = target;
            result.Created = true;
            return result;
        }

        private bool AskRange(bool marked)
        {
            string prompt = (marked ? "Введите прежний" : "Введите выделенный вам свободный") +
                " диапазон номеров O через дефис, например 5000-5999.";
            string input = "";
            while (true)
            {
                input = NXInputBox.GetInputString(prompt, Title + " — Диапазон номеров", input);
                if (String.IsNullOrWhiteSpace(input)) return false;
                string[] ends = input.Trim().Split(new char[] { '-', '–', '—' }, StringSplitOptions.None);
                if (ends.Length == 2 &&
                    Int32.TryParse(ends[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out StartNumber) &&
                    Int32.TryParse(ends[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out EndNumber) &&
                    StartNumber >= 1 && EndNumber >= StartNumber) return true;
                prompt = "Нужны два целых положительных числа через дефис, от меньшего к большему. Например 5000-5999.";
            }
        }

        private static void Write(FileStream stream, byte[] bytes)
        {
            stream.Position = 0;
            stream.Write(bytes, 0, bytes.Length);
            stream.SetLength(bytes.Length);
            stream.Flush(true);
        }

        private void CreateRegistry(string iniPath, string target, string updated)
        {
            // Оба файла удерживаем до конца записи. Существующую книгу не открываем на перезапись.
            bool newIni = original == null, madeIni = false, madeBook = false;
            byte[] template = Convert.FromBase64String(EmptyRegistry);
            try
            {
                using (FileStream ini = new FileStream(iniPath, newIni ? FileMode.CreateNew : FileMode.Open,
                    updated == original ? FileAccess.Read : FileAccess.ReadWrite, FileShare.None))
                {
                    madeIni = newIni;
                    if (!newIni)
                    {
                        using (MemoryStream current = new MemoryStream())
                        {
                            ini.CopyTo(current);
                            if (Utf8.GetString(current.ToArray()) != original)
                                throw new IOException("Настройки изменены другим пользователем. Повторите запуск.");
                        }
                    }
                    using (FileStream book = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        madeBook = true;
                        Write(book, template);
                        if (updated != original)
                        {
                            try { Write(ini, Utf8.GetBytes(updated)); }
                            catch
                            {
                                if (!newIni) Write(ini, Utf8.GetBytes(original));
                                throw;
                            }
                        }
                    }
                }
            }
            catch (Exception error)
            {
                string message = "Не удалось создать Excel-реестр или сохранить настройки. Папки NX не изменены.\n" +
                    target + "\n" + iniPath + "\n" + ErrorText(error);
                try
                {
                    if (madeBook) File.Delete(target);
                    if (madeIni) File.Delete(iniPath);
                }
                catch (Exception cleanup) { message += "\nОшибка при отмене создания файлов: " + ErrorText(cleanup); }
                throw new IOException(message, error);
            }
        }

        private static Settings Load(string path)
        {
            Settings result = new Settings();
            result.original = Utf8.GetString(File.ReadAllBytes(path));
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            // Запоминаем границы значения: при выборе другой папки сохраняем BOM, комментарии и переводы строк.
            string[] lines = result.original.Split('\n');
            int nextLine = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                int offset = nextLine;
                nextLine += lines[i].Length + 1;
                string s = lines[i].Trim().TrimStart('\uFEFF');
                if (s.Length == 0 || s.StartsWith(";") || s.StartsWith("#")) continue;
                if (s.StartsWith("[") && s.EndsWith("]")) { section = s.Substring(1, s.Length - 2).Trim(); continue; }
                if (!section.Equals("Numbering", StringComparison.OrdinalIgnoreCase)) continue;
                int equal = s.IndexOf('=');
                if (equal <= 0) throw new Exception("Ошибка .ini в строке " + (i + 1) + ": ожидается Параметр=Значение.");
                string key = s.Substring(0, equal).Trim(); string val = s.Substring(equal + 1).Trim();
                if (values.ContainsKey(key)) throw new Exception("Параметр .ini указан дважды: " + key);
                if (!key.Equals("Prefix", StringComparison.OrdinalIgnoreCase) && !key.Equals("StartNumber", StringComparison.OrdinalIgnoreCase) &&
                    !key.Equals("EndNumber", StringComparison.OrdinalIgnoreCase) && !key.Equals("RegistryFile", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Неизвестный параметр .ini: " + key);
                values.Add(key, val);
                if (key.Equals("RegistryFile", StringComparison.OrdinalIgnoreCase))
                {
                    result.valueAt = offset + lines[i].IndexOf(val, lines[i].IndexOf('=') + 1, StringComparison.Ordinal);
                    result.valueLength = val.Length;
                }
            }
            string[] required = { "Prefix", "StartNumber", "EndNumber", "RegistryFile" };
            for (int i = 0; i < required.Length; i++) if (!values.ContainsKey(required[i]) || values[required[i]].Length == 0)
                throw new Exception("В .ini отсутствует значение: " + required[i]);
            result.Prefix = values["Prefix"];
            if (result.Prefix.Length > 8) throw new Exception("Prefix: допустимо от 1 до 8 заглавных латинских букв.");
            for (int i = 0; i < result.Prefix.Length; i++) if (result.Prefix[i] < 'A' || result.Prefix[i] > 'Z')
                throw new Exception("Prefix должен содержать заглавные латинские буквы. Для O1659 укажите O.");
            if (!Int32.TryParse(values["StartNumber"], NumberStyles.None, CultureInfo.InvariantCulture, out result.StartNumber) ||
                !Int32.TryParse(values["EndNumber"], NumberStyles.None, CultureInfo.InvariantCulture, out result.EndNumber) ||
                result.StartNumber < 1 || result.EndNumber < result.StartNumber)
                throw new Exception("Проверьте StartNumber и EndNumber: нужны целые положительные числа, начало не больше конца.");
            string registry = values["RegistryFile"];
            result.RegistryPath = Path.GetFullPath(Path.IsPathRooted(registry) ? registry : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), registry));
            if (!Path.GetExtension(result.RegistryPath).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new Exception("RegistryFile должен указывать на файл .xlsx.");
            return result;
        }
    }

    private sealed class Record
    {
        public string Name, ProjectName, ProjectPath, OldName, State, Id, Note;
        public int Number, Row;
        public DateTime When;
    }

    private sealed class RecordSnapshot
    {
        public Record Record;
        public string OldName, State, Note;
        public DateTime When;
        public RecordSnapshot(Record r)
        { Record = r; OldName = r.OldName; State = r.State; Note = r.Note; When = r.When; }
    }

    // Прямое чтение/обновление Open XML. Все посторонние части книги сохраняются.
    private sealed class Registry
    {
        private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly string[] Headers = { "Имя папки", "Номер", "Проект", "Полный путь проекта", "Дата и время", "Прежнее имя", "Состояние", "ID записи", "Примечание" };
        public List<Record> Records = new List<Record>();
        public Dictionary<string, Record> ById = new Dictionary<string, Record>(StringComparer.Ordinal);
        public Dictionary<string, Record> ByName = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<int, bool> numbers = new Dictionary<int, bool>();
        private Dictionary<string, byte[]> entries;
        private List<string> strings = new List<string>();
        private Dictionary<int, XmlElement> rows = new Dictionary<int, XmlElement>();
        private XmlDocument sheet;
        private XmlNamespaceManager nsm;
        private XmlElement data;
        private string path, sheetPath;
        private byte[] lastSaved;
        private string[] styles = new string[9];
        private int lastRow = 1;

        public static Registry Load(string path)
        {
            Registry r = new Registry(); r.path = path;
            r.lastSaved = ReadExclusive(path);
            r.entries = ZipParts.Read(r.lastSaved);
            XmlDocument workbook = Parse(r.Entry("xl/workbook.xml"));
            XmlNamespaceManager wns = Manager(workbook);
            XmlElement properties = workbook.SelectSingleNode("/s:workbook/s:workbookPr", wns) as XmlElement;
            if (properties != null && (properties.GetAttribute("date1904") == "1" || properties.GetAttribute("date1904") == "true"))
                throw new Exception("Реестр использует систему дат 1904. Нужен исходный формат книги из комплекта.");
            XmlElement info = workbook.SelectSingleNode("/s:workbook/s:sheets/s:sheet[@name='Реестр']", wns) as XmlElement;
            if (info == null) throw new Exception("В книге отсутствует лист «Реестр».");
            string rid = info.GetAttribute("id", RelNs);
            XmlDocument relations = Parse(r.Entry("xl/_rels/workbook.xml.rels"));
            foreach (XmlNode node in relations.DocumentElement.ChildNodes)
            {
                XmlElement rel = node as XmlElement;
                if (rel != null && rel.GetAttribute("Id") == rid)
                {
                    string target = rel.GetAttribute("Target");
                    if (rel.GetAttribute("TargetMode").Equals("External", StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Лист реестра ссылается на внешний файл. Нужен обычный .xlsx из комплекта.");
                    r.sheetPath = ResolvePackagePart("xl/workbook.xml", target);
                }
            }
            if (String.IsNullOrEmpty(r.sheetPath)) throw new Exception("Не найден XML листа «Реестр».");
            if (r.entries.ContainsKey("xl/sharedStrings.xml"))
            {
                XmlDocument shared = Parse(r.Entry("xl/sharedStrings.xml"));
                foreach (XmlNode si in shared.DocumentElement.ChildNodes) r.strings.Add(ReadText(si));
            }
            r.sheet = Parse(r.Entry(r.sheetPath)); r.nsm = Manager(r.sheet);
            r.data = r.sheet.SelectSingleNode("/s:worksheet/s:sheetData", r.nsm) as XmlElement;
            if (r.data == null) throw new Exception("Повреждена структура листа «Реестр».");
            foreach (XmlNode node in r.data.ChildNodes)
            {
                XmlElement row = node as XmlElement; if (row == null || row.LocalName != "row") continue;
                int number;
                if (!Int32.TryParse(row.GetAttribute("r"), out number) || number < 1 || r.rows.ContainsKey(number))
                    throw new Exception("Некорректный номер строки в реестре.");
                r.rows.Add(number, row);
            }
            for (int c = 0; c < Headers.Length; c++) if (r.Value(1, c) != Headers[c])
                throw new Exception("Неверный заголовок столбца " + Column(c) + ". Ожидается: «" + Headers[c] + "».");
            for (int c = 0; c < 9; c++)
            {
                XmlElement cell = r.Cell(2, c); r.styles[c] = cell == null ? "" : cell.GetAttribute("s");
            }
            foreach (KeyValuePair<int, XmlElement> pair in r.rows)
            {
                if (pair.Key <= 1) continue;
                string[] v = new string[9]; bool empty = true;
                for (int c = 0; c < 9; c++) { v[c] = r.Value(pair.Key, c); if (v[c].Length > 0) empty = false; }
                if (empty) continue;
                Record rec = new Record(); rec.Row = pair.Key;
                int number; double stamp; Guid parsedId;
                if (!Int32.TryParse(v[1], NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1 ||
                    !Double.TryParse(v[4], NumberStyles.Float, CultureInfo.InvariantCulture, out stamp) ||
                    !Guid.TryParseExact(v[7], "N", out parsedId) || v[2].Length == 0 || v[3].Length == 0 ||
                    (v[6] != Pending && v[6] != Assigned && v[6] != Cancelled))
                    throw new Exception("Неполная или повреждённая запись в строке " + pair.Key + ". Папки не изменены.");
                string tail = number.ToString(CultureInfo.InvariantCulture);
                if (!v[0].EndsWith(tail, StringComparison.Ordinal) || v[0].Length <= tail.Length)
                    throw new Exception("Имя папки и номер не совпадают в строке " + pair.Key + ".");
                rec.Name = v[0]; rec.Number = number; rec.ProjectName = v[2]; rec.ProjectPath = v[3];
                rec.When = DateTime.FromOADate(stamp); rec.OldName = v[5]; rec.State = v[6]; rec.Id = v[7]; rec.Note = v[8];
                r.AddIndex(rec); r.lastRow = Math.Max(r.lastRow, pair.Key);
            }
            if (r.styles[4].Length == 0) throw new Exception("В реестре отсутствует формат даты/времени. Используйте исходную структуру книги.");
            return r;
        }

        private void AddIndex(Record r)
        {
            if (ById.ContainsKey(r.Id) || ByName.ContainsKey(r.Name) || numbers.ContainsKey(r.Number))
                throw new Exception("В Excel-реестре повторяется номер, имя или ID записи: " + r.Name + ".");
            Records.Add(r); ById.Add(r.Id, r); ByName.Add(r.Name, r); numbers.Add(r.Number, true);
        }
        public void Append(Record r)
        {
            if (lastRow >= 1048576) throw new Exception("В Excel-реестре закончились строки.");
            r.Row = ++lastRow; AddIndex(r); WriteRecord(r); UpdateRange();
        }
        public void RemoveUnused(List<Record> unused)
        {
            // Перемещаем только ячейки реестра A:I. Сохраняем их значения, типы и стили,
            // в том числе у записей других проектов, следующих за удалённой строкой.
            Dictionary<int, bool> deleted = new Dictionary<int, bool>();
            foreach (Record r in unused)
            {
                if (r.State != Assigned || !ById.ContainsKey(r.Id) || ById[r.Id] != r)
                    throw new Exception("Нельзя освободить неподтверждённый номер: " + r.Name);
                deleted.Add(r.Row, true);
            }
            Records.Sort(delegate(Record a, Record b) { return a.Row.CompareTo(b.Row); });
            Queue<int> gaps = new Queue<int>();
            List<Record> kept = new List<Record>();
            foreach (Record r in Records)
            {
                int source = r.Row;
                if (deleted.ContainsKey(source))
                {
                    for (int c = 0; c < Headers.Length; c++)
                    {
                        XmlElement cell = Cell(source, c);
                        if (cell != null) rows[source].RemoveChild(cell);
                    }
                    ById.Remove(r.Id); ByName.Remove(r.Name); numbers.Remove(r.Number);
                    gaps.Enqueue(source);
                    continue;
                }
                if (gaps.Count > 0)
                {
                    int target = gaps.Dequeue();
                    for (int c = Headers.Length - 1; c >= 0; c--)
                    {
                        XmlElement cell = Cell(source, c);
                        if (cell == null) continue;
                        rows[source].RemoveChild(cell);
                        cell.SetAttribute("r", Column(c) + target.ToString(CultureInfo.InvariantCulture));
                        rows[target].PrependChild(cell);
                    }
                    r.Row = target;
                    gaps.Enqueue(source);
                }
                kept.Add(r);
            }
            Records = kept;
            lastRow = kept.Count == 0 ? 1 : kept[kept.Count - 1].Row;
            foreach (int row in gaps)
            {
                if (row == 2)
                {
                    // В пустой книге строка 2 задаёт форматы, в частности формат даты E2.
                    for (int c = Headers.Length - 1; c >= 0; c--)
                    {
                        XmlElement cell = sheet.CreateElement("c", Ns);
                        cell.SetAttribute("r", Column(c) + "2");
                        if (styles[c].Length > 0) cell.SetAttribute("s", styles[c]);
                        rows[2].PrependChild(cell);
                    }
                }
                else if (!rows[row].HasChildNodes)
                {
                    data.RemoveChild(rows[row]);
                    rows.Remove(row);
                }
            }
            UpdateRange();
        }
        public void SetState(Record r, string state, string note)
        {
            r.State = state; r.Note = note; Put(r.Row, 6, state, false); Put(r.Row, 8, note, false);
        }
        public void Reassign(Record r, string oldName, DateTime when)
        {
            string entry = when.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) +
                ": порядок дерева, «" + oldName + "» → " + r.Name +
                ". Предыдущее назначение: " + r.When.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) +
                ", исходное имя «" + r.OldName + "».";
            string history = r.Note;
            if (history.StartsWith(ReserveNote, StringComparison.Ordinal))
                history = "Предыдущий " + Char.ToLowerInvariant(history[0]) + history.Substring(1);
            r.Note = AppendNote(history, entry);
            r.OldName = oldName; r.When = when; r.State = Assigned;
            WriteRecord(r);
        }
        public void ReserveForProject(Record r, DateTime when)
        {
            if (r.Note.StartsWith(ReserveNote, StringComparison.Ordinal)) return;
            string entry = ReserveNote + when.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) +
                ": после изменения дерева номер не назначен папке; доступен только этому проекту.";
            // Состояние остаётся «Присвоен»: схема XLSX совместима с прежними
            // реестрами и восстановителем. Резерв определяется по дереву и владельцу.
            r.Note = ShortText(entry + (String.IsNullOrEmpty(r.Note) ? "" : "\n" + r.Note), 32000);
            Put(r.Row, 8, r.Note, false);
        }
        public void Restore(RecordSnapshot saved)
        {
            Record r = saved.Record;
            r.OldName = saved.OldName; r.State = saved.State; r.Note = saved.Note; r.When = saved.When;
            WriteRecord(r);
        }
        private void WriteRecord(Record r)
        {
            string[] values = { r.Name, r.Number.ToString(CultureInfo.InvariantCulture), r.ProjectName, r.ProjectPath,
                r.When.ToOADate().ToString("R", CultureInfo.InvariantCulture), r.OldName, r.State, r.Id, r.Note };
            for (int i = 0; i < values.Length; i++) Put(r.Row, i, values[i], i == 1 || i == 4);
        }
        private void Put(int rowNumber, int column, string value, bool numeric)
        {
            XmlElement row;
            if (!rows.TryGetValue(rowNumber, out row))
            {
                row = sheet.CreateElement("row", Ns); row.SetAttribute("r", rowNumber.ToString(CultureInfo.InvariantCulture));
                row.SetAttribute("ht", "24"); row.SetAttribute("customHeight", "1");
                XmlNode next = null;
                foreach (XmlNode existing in data.ChildNodes)
                    if (existing is XmlElement && Int32.Parse(((XmlElement)existing).GetAttribute("r"), CultureInfo.InvariantCulture) > rowNumber) { next = existing; break; }
                data.InsertBefore(row, next); rows.Add(rowNumber, row);
            }
            XmlElement old = Cell(rowNumber, column);
            XmlElement cell = sheet.CreateElement("c", Ns);
            string address = Column(column) + rowNumber.ToString(CultureInfo.InvariantCulture);
            cell.SetAttribute("r", address);
            string style = old != null ? old.GetAttribute("s") : styles[column];
            if (style.Length > 0) cell.SetAttribute("s", style);
            if (numeric) { XmlElement v = sheet.CreateElement("v", Ns); v.InnerText = value; cell.AppendChild(v); }
            else
            {
                cell.SetAttribute("t", "inlineStr"); XmlElement inline = sheet.CreateElement("is", Ns);
                XmlElement text = sheet.CreateElement("t", Ns); text.SetAttribute("space", "http://www.w3.org/XML/1998/namespace", "preserve");
                text.InnerText = value ?? ""; inline.AppendChild(text); cell.AppendChild(inline);
            }
            if (old != null) row.ReplaceChild(cell, old);
            else
            {
                XmlNode next = null;
                foreach (XmlNode current in row.ChildNodes)
                {
                    XmlElement c = current as XmlElement;
                    if (c != null && c.LocalName == "c" && ColumnIndex(c.GetAttribute("r")) > column) { next = c; break; }
                }
                row.InsertBefore(cell, next);
            }
        }
        private XmlElement Cell(int row, int col)
        {
            XmlElement element; if (!rows.TryGetValue(row, out element)) return null;
            string address = Column(col) + row.ToString(CultureInfo.InvariantCulture);
            foreach (XmlNode node in element.ChildNodes)
            {
                XmlElement c = node as XmlElement;
                if (c != null && c.LocalName == "c" && c.GetAttribute("r") == address) return c;
            }
            return null;
        }
        private string Value(int row, int col)
        {
            XmlElement cell = Cell(row, col); if (cell == null) return "";
            if (cell.SelectSingleNode("s:f", nsm) != null) throw new Exception("Формулы в записях реестра не поддерживаются: " + cell.GetAttribute("r"));
            string type = cell.GetAttribute("t");
            if (type == "inlineStr") return ReadText(cell);
            XmlNode v = cell.SelectSingleNode("s:v", nsm);
            string value = v == null ? "" : v.InnerText;
            if (type == "s")
            {
                int index; if (!Int32.TryParse(value, out index) || index < 0 || index >= strings.Count) throw new Exception("Повреждена таблица строк Excel.");
                return strings[index];
            }
            return value;
        }
        private void UpdateRange()
        {
            string range = "A1:I" + Math.Max(2, lastRow).ToString(CultureInfo.InvariantCulture);
            XmlElement dimension = sheet.SelectSingleNode("/s:worksheet/s:dimension", nsm) as XmlElement;
            if (dimension != null) dimension.SetAttribute("ref", range);
            XmlElement filter = sheet.SelectSingleNode("/s:worksheet/s:autoFilter", nsm) as XmlElement;
            if (filter != null) filter.SetAttribute("ref", range);
            List<string> keys = new List<string>(entries.Keys);
            for (int i = 0; i < keys.Count; i++) if (keys[i].StartsWith("xl/tables/", StringComparison.Ordinal) && keys[i].EndsWith(".xml", StringComparison.Ordinal))
            {
                XmlDocument table = Parse(entries[keys[i]]);
                if (table.DocumentElement.GetAttribute("name") != "NXNumberingRegister") continue;
                table.DocumentElement.SetAttribute("ref", range);
                foreach (XmlNode node in table.DocumentElement.ChildNodes)
                    if (node is XmlElement && node.LocalName == "autoFilter") ((XmlElement)node).SetAttribute("ref", range);
                entries[keys[i]] = Bytes(table);
            }
        }

        public void SaveAtomic()
        {
            entries[sheetPath] = Bytes(sheet);
            byte[] bytes = ZipParts.Write(entries);
            // Не перезаписываем книгу, которую кто-то успел изменить извне.
            byte[] current = ReadExclusive(path);
            if (!EqualBytes(current, lastSaved)) throw new Exception("Excel-реестр изменён другой программой. Повторите запуск после проверки реестра.");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream fs = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { fs.Write(bytes, 0, bytes.Length); fs.Flush(true); }
                // Никакого удаления оригинала при ошибке. Replace либо заменит его
                // полностью, либо оставит исходный файл; .bak содержит предыдущую версию.
                File.Replace(temporary, path, path + ".bak");
                lastSaved = bytes;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static byte[] ReadExclusive(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                using (MemoryStream ms = new MemoryStream()) { fs.CopyTo(ms); return ms.ToArray(); }
            }
            catch (IOException ex) { throw new Exception("Не удалось открыть Excel-реестр для записи. Закройте его в Excel и повторите запуск.\n" + path + "\n" + ex.Message); }
        }
        private byte[] Entry(string name)
        {
            byte[] value; if (!entries.TryGetValue(name, out value)) throw new Exception("В книге отсутствует обязательная часть: " + name);
            return value;
        }
        private static bool EqualBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static XmlDocument Parse(byte[] bytes)
        {
            XmlDocument doc = new XmlDocument(); doc.XmlResolver = null;
            XmlReaderSettings s = new XmlReaderSettings(); s.DtdProcessing = DtdProcessing.Prohibit; s.XmlResolver = null;
            using (MemoryStream ms = new MemoryStream(bytes)) using (XmlReader xr = XmlReader.Create(ms, s)) doc.Load(xr);
            return doc;
        }
        private static byte[] Bytes(XmlDocument doc)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                XmlWriterSettings s = new XmlWriterSettings(); s.Encoding = new UTF8Encoding(false); s.Indent = false;
                using (XmlWriter xw = XmlWriter.Create(ms, s)) doc.Save(xw);
                return ms.ToArray();
            }
        }
        private static XmlNamespaceManager Manager(XmlDocument doc)
        {
            XmlNamespaceManager result = new XmlNamespaceManager(doc.NameTable); result.AddNamespace("s", Ns); return result;
        }
        private static string ReadText(XmlNode root)
        {
            StringBuilder text = new StringBuilder();
            if (root.LocalName == "t") text.Append(root.InnerText);
            else foreach (XmlNode child in root.ChildNodes)
                if (child.LocalName != "rPh" && child.LocalName != "phoneticPr") text.Append(ReadText(child));
            return text.ToString();
        }
        private static string Column(int col) { return ((char)('A' + col)).ToString(); }
        private static int ColumnIndex(string address)
        {
            int n = 0;
            for (int i = 0; i < address.Length && address[i] >= 'A' && address[i] <= 'Z'; i++) n = n * 26 + address[i] - 'A' + 1;
            return n - 1;
        }
    }

    // Reflection избавляет C#-журнал NX от требования вручную подключать
    // System.IO.Compression.dll в настройках компиляции журнала.
    private static class ZipParts
    {
        private static Type ArchiveType()
        {
            string[] names = {
                "System.IO.Compression.ZipArchive, System.IO.Compression",
                "System.IO.Compression.ZipArchive, System.IO.Compression, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"
            };
            for (int i = 0; i < names.Length; i++)
            {
                Type t = Type.GetType(names[i], false); if (t != null) return t;
            }
            throw new Exception("Не найден штатный компонент System.IO.Compression. Проверьте библиотеки .NET, поставляемые вместе с NX.");
        }
        private static object Archive(Stream stream, bool create)
        {
            Type t = ArchiveType(); Type mode = t.Assembly.GetType("System.IO.Compression.ZipArchiveMode", true);
            return Activator.CreateInstance(t, new object[] { stream, Enum.Parse(mode, create ? "Create" : "Read"), true });
        }
        public static Dictionary<string, byte[]> Read(byte[] bytes)
        {
            Dictionary<string, byte[]> result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            using (MemoryStream ms = new MemoryStream(bytes))
            {
                object archive = Archive(ms, false);
                try
                {
                    IEnumerable entries = (IEnumerable)archive.GetType().GetProperty("Entries").GetValue(archive, null);
                    foreach (object entry in entries)
                    {
                        Type t = entry.GetType(); string name = (string)t.GetProperty("FullName").GetValue(entry, null);
                        if (result.ContainsKey(name)) throw new Exception("Повторная часть XLSX: " + name);
                        using (Stream source = (Stream)t.GetMethod("Open", Type.EmptyTypes).Invoke(entry, null))
                        using (MemoryStream content = new MemoryStream()) { source.CopyTo(content); result.Add(name, content.ToArray()); }
                    }
                }
                finally { ((IDisposable)archive).Dispose(); }
            }
            return result;
        }
        public static byte[] Write(Dictionary<string, byte[]> entries)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                object archive = Archive(ms, true);
                try
                {
                    MethodInfo create = archive.GetType().GetMethod("CreateEntry", new Type[] { typeof(string) });
                    foreach (KeyValuePair<string, byte[]> pair in entries)
                    {
                        object entry = create.Invoke(archive, new object[] { pair.Key });
                        using (Stream output = (Stream)entry.GetType().GetMethod("Open", Type.EmptyTypes).Invoke(entry, null))
                            output.Write(pair.Value, 0, pair.Value.Length);
                    }
                }
                finally { ((IDisposable)archive).Dispose(); }
                return ms.ToArray();
            }
        }
    }

    // Путь внутри XLSX — последовательность имён ZIP-частей, а не путь Windows.
    // Разрешаем относительные ссылки без дополнительной сборки System.Private.Uri.
    private static string ResolvePackagePart(string basePart, string target)
    {
        if (String.IsNullOrEmpty(target) || target.IndexOf(':') >= 0 ||
            target.StartsWith("//", StringComparison.Ordinal) || target.IndexOf('?') >= 0 || target.IndexOf('#') >= 0)
            throw new Exception("Некорректная ссылка на лист внутри XLSX: " + target);
        target = target.Replace('\\', '/');
        string combined = target.StartsWith("/", StringComparison.Ordinal)
            ? target.Substring(1)
            : basePart.Substring(0, basePart.LastIndexOf('/') + 1) + target;
        List<string> parts = new List<string>();
        string[] tokens = combined.Split('/');
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (token.Length == 0 || token == ".") continue;
            if (token == "..")
            {
                if (parts.Count == 0) throw new Exception("Ссылка на лист выходит за пределы XLSX.");
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(token);
        }
        if (parts.Count == 0) throw new Exception("Пустая ссылка на лист внутри XLSX.");
        return String.Join("/", parts.ToArray());
    }

    // Точная копия templates/NX_Numbering_Register_v1.0.xlsx для автономного первого запуска.
    private const string EmptyRegistry =
        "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" +
        "EYoMItonQknk8VFSHl6pI9FhvotPqN9u0bpvO0HbqQ+adVw8wuJ/HmEeBMyjXe6NYpqo/BUWNCKK8USGLJX37S/KMWb54m/9AVBLAwQUAAAACABI" +
        "ZzRdNm8KkLgBAACVAwAAFAAAAHhsL3RhYmxlcy90YWJsZTEueG1sfVJPb9MwHP0qlu80aYGxVcsmNDSpEvSwceDqNW5jyX8i26HZrSsHDiDtwmEX" +
        "hPgGFVJYNtb0K/z8jVBS8BamcLOe33t+v+ff/mEuOHpPtWFKRrjfCzGicqJiJmcRzuz0yS4+PNjPh5accYpYHOE+RpIIGuHxu3EmzqhmcnZCZ8xY" +
        "qjGKmUk5OR93MzSdRvhlfzgaYJRQElN9ouZHKpO28bbKEm7uofABdJqouWygXHBphnmEE2vTYRCYSUIFMT2VUpkLPlVaEGt6Ss8Ck2pKYpNQagUP" +
        "BmG4EwjCJK6nIplVx4xbqluxAj/xkeKZkAZNtmH28D837UbgCu7cJYINrGADt1A+tmoEAy/4ChXcQeEWHcynnvnNLaCCAm7dsoP77J4LFfyCtfsE" +
        "Nwg27oNbus/1wTvAqsPjuff4Aquah6BE8MMtoKhH61DttFIW8BPWUECBoPyP6IUXfYfKXbglVO4S1lBC0aHY/asYvUJw3XRcuovOlvdaqcqm54+w" +
        "evBE0P5lb3Jqzzkdyan6Y/DWg29ozDIxwMgkan7MtLFbbbOUNfaaPILqxbWapdQ0q1JDW4ZHw1aag99QSwMEFAAAAAAASGc0XdybgbQoAQAAKAEA" +
        "AAsAAABfcmVscy8ucmVsc++7vzw/eG1sIHZlcnNpb249IjEuMCIgZW5jb2Rpbmc9InV0Zi04Ij8+PFJlbGF0aW9uc2hpcHMgeG1sbnM9Imh0dHA6" +
        "Ly9zY2hlbWFzLm9wZW54bWxmb3JtYXRzLm9yZy9wYWNrYWdlLzIwMDYvcmVsYXRpb25zaGlwcyI+PFJlbGF0aW9uc2hpcCBUeXBlPSJodHRwOi8v" +
        "c2NoZW1hcy5vcGVueG1sZm9ybWF0cy5vcmcvb2ZmaWNlRG9jdW1lbnQvMjAwNi9yZWxhdGlvbnNoaXBzL29mZmljZURvY3VtZW50IiBUYXJnZXQ9" +
        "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";

    public static int GetUnloadOption(string dummy) { return (int)Session.LibraryUnloadOption.Immediately; }
}
