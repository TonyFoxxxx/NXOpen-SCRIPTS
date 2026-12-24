using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NXOpen;
using NXOpen.CAM;

namespace NXOpen
{
    public enum Tag { Null = 0 }
    public class NXObject
    {
        static int serial;
        public Tag Tag = (Tag)(++serial);
        public enum AttributeType { String }
        public Dictionary<string, string> Attributes = new Dictionary<string, string>();
        public bool HasUserAttribute(string title, AttributeType type, int index) { return Attributes.ContainsKey(title); }
        public string GetStringUserAttribute(string title, int index) { return Attributes[title]; }
        public void SetUserAttribute(string title, int index, string value, Update.Option option) { Attributes[title] = value; }
    }
    public class Update { public enum Option { Now } }
    public class Part { public string FullPath; public CAMSetup CAMSetup = new CAMSetup(); }
    public class PartCollection { public Part Work; }
    public class Session
    {
        public enum MarkVisibility { Visible }
        public enum LibraryUnloadOption { Immediately }
        public struct UndoMarkId { }
        public PartCollection Parts = new PartCollection();
        public string ExecutingJournal;
        private Action undo;
        public static Session GetSession() { return new Session(); }
        public UndoMarkId SetUndoMark(MarkVisibility visibility, string title)
        {
            List<Action> changes = new List<Action>();
            foreach (NCGroup g in Parts.Work.CAMSetup.CAMGroupCollection)
            {
                NCGroup group = g;
                string name = g.Name;
                Dictionary<string, string> attributes = new Dictionary<string, string>(g.Attributes);
                changes.Add(delegate { group.Name = name; group.Attributes = attributes; });
            }
            undo = delegate { foreach (Action change in changes) change(); };
            return new UndoMarkId();
        }
        public void UndoToMark(UndoMarkId mark, string title) { undo(); }
    }
    public class UI
    {
        public NXMessageBox NXMessageBox = new NXMessageBox();
        public static UI GetUI() { return new UI(); }
    }
    public class NXMessageBox
    {
        public enum DialogType { Information, Error, Question }
        public static int Answer, Questions;
        public int Show(string title, DialogType type, string message)
        {
            if (type != DialogType.Question) return 0;
            Questions++;
            return Answer;
        }
    }
}
namespace NXOpenUI
{
    public static class NXInputBox
    {
        public static Queue<string> Answers = new Queue<string>();
        public static string GetInputString(string prompt, string title, string value) { return Answers.Dequeue(); }
    }
}
namespace NXOpen.CAM
{
    public class CAMObject : NXObject { public string Name; }
    public class Operation : CAMObject { }
    public class NCGroup : CAMObject
    {
        public List<CAMObject> Members = new List<CAMObject>();
        public string FailName;
        public Action AfterRename;
        public CAMObject[] GetMembers() { return Members.ToArray(); }
        public void SetName(string name)
        {
            if (name == FailName) throw new Exception("Injected NX rename failure");
            Name = name;
            if (AfterRename != null) AfterRename();
        }
    }
    public class CAMSetup
    {
        public enum View { ProgramOrder }
        public NCGroup Root = new NCGroup { Name = "NC_PROGRAM" };
        public List<NCGroup> CAMGroupCollection = new List<NCGroup>();
        public List<Operation> CAMOperationCollection = new List<Operation>();
        public NCGroup GetRoot(View view) { return Root; }
    }
}

public class Checks
{
    static string template, root;
    const BindingFlags Fields = BindingFlags.Public | BindingFlags.Instance;
    static Type registryType = typeof(NX_Number_Program_Folders).GetNestedType("Registry", BindingFlags.NonPublic);
    static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    static string Field(object record, string name) { return Convert.ToString(record.GetType().GetField(name, Fields).GetValue(record)); }
    static object Registry(string file) { return registryType.GetMethod("Load").Invoke(null, new object[] { file }); }
    static object Record(string file, int number)
    {
        foreach (object record in (IEnumerable)registryType.GetField("Records").GetValue(Registry(file)))
            if (Field(record, "Number") == number.ToString()) return record;
        throw new Exception("Missing record " + number);
    }
    static int Count(string file) { return ((ICollection)registryType.GetField("Records").GetValue(Registry(file))).Count; }
    static void State(string file, int number, string state, string note = "test interrupted issue")
    {
        object registry = Registry(file);
        foreach (object record in (IEnumerable)registryType.GetField("Records").GetValue(registry))
            if (Field(record, "Number") == number.ToString())
                registryType.GetMethod("SetState").Invoke(registry, new object[] { record, state, note });
        registryType.GetMethod("SaveAtomic").Invoke(registry, null);
    }
    sealed class Case
    {
        public string Folder, Ini, Book;
        public Part Part;
        public Session Session;
        public List<NCGroup> Groups = new List<NCGroup>();
        public Case(string name, int count)
        {
            Folder = Path.Combine(root, name); Directory.CreateDirectory(Folder);
            Ini = Path.Combine(Folder, "settings.ini"); Book = Path.Combine(Folder, "register.xlsx");
            File.Copy(template, Book);
            File.WriteAllText(Ini, "[Numbering]\nPrefix=O\nStartNumber=1686\nEndNumber=1700\nRegistryFile=register.xlsx\n");
            Part = new Part { FullPath = Path.Combine(Folder, "Part.prt") }; File.WriteAllText(Part.FullPath, "fixture");
            Part.CAMSetup.CAMGroupCollection.Add(Part.CAMSetup.Root);
            Session = new Session(); Session.Parts.Work = Part;
            for (int i = 0; i < count; i++) Add("O_new_" + i);
            Run();
        }
        public NCGroup Add(string name, bool withOperation = true)
        {
            NCGroup group = new NCGroup { Name = name };
            Groups.Add(group); Part.CAMSetup.Root.Members.Add(group); Part.CAMSetup.CAMGroupCollection.Add(group);
            if (withOperation) AddOperation(group);
            return group;
        }
        public void AddOperation(NCGroup group)
        {
            Operation op = new Operation { Name = "CUT_" + group.Tag };
            group.Members.Add(op);
            Part.CAMSetup.CAMOperationCollection.Add(op);
        }
        public void Delete(int index)
        {
            NCGroup group = Groups[index]; Groups.RemoveAt(index);
            Part.CAMSetup.Root.Members.Remove(group); Part.CAMSetup.CAMGroupCollection.Remove(group);
        }
        public string Run() { return NX_Number_Program_Folders.Execute(Session, Part, Ini); }
        public string Choose(string path)
        {
            return NX_Number_Program_Folders.Execute(Session, Part, Ini, delegate { return path; });
        }
        public void Names(params string[] names)
        {
            Assert(names.Length == Groups.Count, "Folder count");
            for (int i = 0; i < names.Length; i++) Assert(Groups[i].Name == names[i], "Expected " + names[i] + ", got " + Groups[i].Name);
        }
    }
    public static int Main(string[] args)
    {
        return ManagedTestHost.Run(delegate { Check(args); return 0; });
    }
    static void Check(string[] args)
    {
        template = args[0]; root = args[1];
        Case c = new Case("deleted_middle", 5);
        string freedId = Field(Record(c.Book, 1690), "Id");
        c.Delete(3); string report = c.Run(); c.Names("O1686", "O1687", "O1688", "O1689");
        Assert(Count(c.Book) == 4 && report.Contains("Освобождено номеров в Excel: 1.") &&
            report.Contains("O1690"), "Release the unused tail only after closing the gap");
        Assert(Field(Record(c.Book, 1689), "Id") == c.Groups[3].Attributes["NX_NUM_V1_ID"], "Shifted ID retained");
        byte[] before = File.ReadAllBytes(c.Book); c.Run();
        Assert(Convert.ToBase64String(before) == Convert.ToBase64String(File.ReadAllBytes(c.Book)), "Repeat must not rewrite registry");
        c.Add("O_new"); c.Run(); c.Names("O1686", "O1687", "O1688", "O1689", "O1690");
        Assert(Count(c.Book) == 5 && c.Groups[4].Attributes["NX_NUM_V1_ID"] != freedId, "New allocation gets a fresh ID");

        c = new Case("multiple_holes_and_reorder", 5);
        c.Delete(3); c.Delete(0);
        c.Groups.Reverse(); c.Part.CAMSetup.Root.Members.Reverse(); c.Run();
        c.Names("O1686", "O1687", "O1688");
        Assert(Count(c.Book) == 3, "Multiple unused numbers removed in one run");

        c = new Case("manual_non_o", 4);
        c.Groups[1].Name = "Manual"; c.Delete(2); c.Run();
        c.Names("O1686", "Manual", "O1688");
        Assert(!Field(Record(c.Book, 1687), "Note").StartsWith("Резерв этого проекта. "), "Manual folder is not deleted");

        c = new Case("foreign_project", 4);
        Part other = new Part { FullPath = Path.Combine(c.Folder, "Other.prt") }; File.WriteAllText(other.FullPath, "other");
        NCGroup otherGroup = new NCGroup { Name = "O_new" };
        otherGroup.Members.Add(new Operation { Name = "CUT" });
        other.CAMSetup.Root.Members.Add(otherGroup); other.CAMSetup.CAMGroupCollection.Add(otherGroup);
        Session otherSession = new Session(); otherSession.Parts.Work = other;
        NX_Number_Program_Folders.Execute(otherSession, other, c.Ini);
        string otherRecord = Field(Record(c.Book, 1690), "Id");
        c.Delete(1); c.Run(); c.Names("O1686", "O1687", "O1688");
        Assert(otherGroup.Name == "O1690" && Field(Record(c.Book, 1690), "Id") == otherRecord, "Other project's number preserved");
        Assert(Count(c.Book) == 4 && Field(Record(c.Book, 1690), "Row") == "5", "Shift a later project row without changing its ID");
        c.Add("O_new"); c.Run(); Assert(c.Groups[3].Name == "O1691", "Continue after the highest allocated number");

        c = new Case("occupied_name", 4);
        c.Delete(1); c.Part.CAMSetup.CAMOperationCollection.Add(new Operation { Name = "O1687" }); c.Run();
        c.Names("O1686", "O1688", "O1689");

        foreach (string status in new string[] { "Отменён", "Зарезервирован" })
        {
            c = new Case(status == "Отменён" ? "cancelled" : "interrupted", 4);
            State(c.Book, 1687, status); c.Delete(1); c.Run();
            c.Names("O1686", "O1688", "O1689");
            Assert(Field(Record(c.Book, 1687), "State") == status, "Unconfirmed record not reused");
        }

        c = new Case("range_exhausted_with_reserve", 5);
        File.WriteAllText(c.Ini, File.ReadAllText(c.Ini).Replace("EndNumber=1700", "EndNumber=1690"));
        c.Delete(2); c.Run(); c.Add("O_new"); c.Run(); c.Names("O1686", "O1687", "O1688", "O1689", "O1690");

        c = new Case("rollback", 4); c.Delete(1);
        string note = Field(Record(c.Book, 1689), "Note"), oldId = c.Groups[1].Attributes["NX_NUM_V1_ID"];
        c.Groups[1].FailName = "O1687";
        bool failed = false; try { c.Run(); } catch (Exception) { failed = true; }
        Assert(failed, "Expected injected failure"); c.Names("O1686", "O1688", "O1689");
        Assert(c.Groups[1].Attributes["NX_NUM_V1_ID"] == oldId && Field(Record(c.Book, 1689), "Note") == note, "Rollback preserves marks and registry");

        c = new Case("all_removed_then_new", 3);
        while (c.Groups.Count > 0) c.Delete(0);
        c.Run(); Assert(Count(c.Book) == 0, "Last deleted folder also releases its number");
        before = File.ReadAllBytes(c.Book); c.Run();
        Assert(Convert.ToBase64String(before) == Convert.ToBase64String(File.ReadAllBytes(c.Book)), "Empty repeat leaves workbook intact");
        c.Add("O_new"); c.Run(); c.Names("O1686"); Assert(Count(c.Book) == 1, "Empty workbook remains usable");

        c = new Case("missing_record", 3);
        File.Copy(template, c.Book, true);
        failed = false; try { c.Run(); } catch (Exception) { failed = true; }
        Assert(failed, "Lost registry must not reset live marked folders"); c.Names("O1686", "O1687", "O1688");
        CheckRelease();
        CheckEmptyFolders();
        CheckSetup();
        Console.WriteLine("Numbering scenarios passed");
    }
    static void CheckRelease()
    {
        const string legacy = "Резерв этого проекта. 01.01.2026";
        Case c = new Case("legacy", 5);
        State(c.Book, 1690, "Присвоен", legacy); c.Delete(4);
        byte[] before = File.ReadAllBytes(c.Book);
        c.Run(); c.Names("O1686", "O1687", "O1688", "O1689");
        Assert(Convert.ToBase64String(before) == Convert.ToBase64String(File.ReadAllBytes(c.Book)),
            "Legacy reserve alone is not a new deletion");
        c.Add("O_empty", false); c.Run(); c.Delete(4); c.Run();
        Assert(Count(c.Book) == 5, "Deleting an unnumbered folder leaves the reserve intact");
        c.Groups[1].Members.Clear(); c.Groups[2].Name = "Manual"; c.Run();
        Assert(Count(c.Book) == 5, "Moving operations and renaming do not release numbers");
        c.Delete(3); c.Run(); c.Names("O1686", "O1687", "Manual");
        Assert(Count(c.Book) == 3 && Field(Record(c.Book, 1688), "Id") == c.Groups[2].Attributes["NX_NUM_V1_ID"],
            "A new deletion releases both the tail and older unused reserve, retaining excluded folders");

        c = new Case("only_empty_left", 2);
        c.Groups[0].Members.Clear(); c.Delete(1); c.Run(); c.Names("O1686");
        Assert(Count(c.Book) == 1 && Field(Record(c.Book, 1686), "Id") == c.Groups[0].Attributes["NX_NUM_V1_ID"],
            "Keep an empty marked folder when no eligible folders remain");

        c = new Case("legacy_and_replacement", 4);
        State(c.Book, 1689, "Присвоен", legacy); c.Delete(3);
        c.Delete(1); c.Add("O_replacement"); c.Run();
        c.Names("O1686", "O1687", "O1688");
        Assert(Count(c.Book) == 3, "Detect a disappeared ID even when folder count is unchanged");

        c = new Case("cancelled_pending_and_deleted", 5);
        State(c.Book, 1686, "Отменён"); State(c.Book, 1688, "Зарезервирован");
        while (c.Groups.Count > 0) c.Delete(0);
        c.Run();
        Assert(Count(c.Book) == 2 && Field(Record(c.Book, 1686), "State") == "Отменён" &&
            Field(Record(c.Book, 1688), "State") == "Зарезервирован", "Preserve cancelled and pending issues");

        c = new Case("legacy_rollback", 4);
        State(c.Book, 1689, "Присвоен", legacy); c.Delete(3); c.Delete(0);
        c.Groups[0].FailName = "O1686";
        before = File.ReadAllBytes(c.Book);
        bool failed = false;
        try { c.Run(); } catch (Exception) { failed = true; }
        Assert(failed && Convert.ToBase64String(before) == Convert.ToBase64String(File.ReadAllBytes(c.Book)),
            "Failed NX rename must not remove the old reserve");
        c.Groups[0].FailName = null; c.Run(); c.Names("O1686", "O1687");
        Assert(Count(c.Book) == 2, "Retry performs cleanup once");

        c = new Case("external_edit_during_cleanup", 3);
        c.Delete(0);
        c.Groups[0].AfterRename = delegate {
            c.Groups[0].AfterRename = null;
            State(c.Book, 1688, "Присвоен", "Updated independently");
        };
        failed = false;
        try { c.Run(); } catch (Exception ex) { failed = ex.Message.Contains("изменён другой программой"); }
        c.Names("O1687", "O1688");
        Assert(failed && Count(c.Book) == 3 && Field(Record(c.Book, 1688), "Note") == "Updated independently",
            "An external workbook change cancels cleanup and rolls back the NX edits");

        c = new Case("empty_register_after_deletion", 1);
        c.Delete(0); c.Run();
        Assert(Count(c.Book) == 0, "Preserve empty register structure");

        c = new Case("another_project_reserve", 2);
        State(c.Book, 1687, "Присвоен", legacy);
        c.Delete(1);
        Part second = new Part { FullPath = Path.Combine(c.Folder, "Second.prt") };
        File.WriteAllText(second.FullPath, "fixture");
        Session secondSession = new Session(); secondSession.Parts.Work = second;
        NCGroup group = new NCGroup { Name = "O_other" };
        group.Members.Add(new Operation { Name = "CUT" });
        second.CAMSetup.Root.Members.Add(group); second.CAMSetup.CAMGroupCollection.Add(group);
        NX_Number_Program_Folders.Execute(secondSession, second, c.Ini);
        string otherId = group.Attributes["NX_NUM_V1_ID"];
        second.CAMSetup.Root.Members.Clear(); second.CAMSetup.CAMGroupCollection.Clear();
        NX_Number_Program_Folders.Execute(secondSession, second, c.Ini);
        Assert(Count(c.Book) == 2 && Field(Record(c.Book, 1687), "Note") == legacy, "Other project's reserve retained");
        second.CAMSetup.Root.Members.Add(group); second.CAMSetup.CAMGroupCollection.Add(group);
        group.Attributes.Clear();
        NX_Number_Program_Folders.Execute(secondSession, second, c.Ini);
        Assert(group.Attributes["NX_NUM_V1_ID"] != otherId, "Reissue after release gets a new ID");
        c.Delete(0); c.Run();
        Assert(Count(c.Book) == 1 && Field(Record(c.Book, 1688), "Id") == group.Attributes["NX_NUM_V1_ID"],
            "Compaction retains the later project's complete record in row 2");
    }

    static void CheckEmptyFolders()
    {
        Case c = new Case("empty_only", 0);
        Assert(!File.Exists(c.Book + ".lock"), "An empty tree must leave an unused register alone");
        File.Delete(c.Book); File.Delete(c.Ini);
        NCGroup empty = c.Add("O_empty", false);
        empty.Members.Add(new NCGroup { Name = "O_child" });
        empty.Members.Add(new CAMObject { Name = "Not_an_operation" });
        c.Add("Manual");
        int questions = NXMessageBox.Questions;
        Assert(c.Run().Contains("без собственных операций: 2"), "Empty subtree counted");
        Assert(!File.Exists(c.Ini) && !File.Exists(c.Book) && NXMessageBox.Questions == questions,
            "No setup or registry access without eligible folders");
        c.Names("O_empty", "Manual");

        c = new Case("mixed", 0);
        c.Add("O_first");
        empty = c.Add("O_spare", false);
        c.Add("O_last");
        c.Run(); c.Names("O1686", "O_spare", "O1687");
        Assert(empty.Attributes.Count == 0 && Count(c.Book) == 2, "No number or attributes on empty folder");
        c.AddOperation(empty);
        c.Run(); c.Names("O1686", "O1687", "O1688");

        c = new Case("nested", 0);
        NCGroup outer = c.Add("O_top", false);
        NCGroup middle = new NCGroup { Name = "Manual" };
        NCGroup leaf = new NCGroup { Name = "O_cut" };
        c.Part.CAMSetup.CAMGroupCollection.Add(middle);
        c.Part.CAMSetup.CAMGroupCollection.Add(leaf);
        outer.Members.Add(middle); middle.Members.Add(leaf); c.AddOperation(leaf);
        c.Run();
        Assert(outer.Name == "O_top" && leaf.Name == "O1686" && middle.Name == "Manual" &&
            outer.Attributes.Count == 0 && Count(c.Book) == 1, "Only directly contained operations qualify");
        middle.Name = "O_only_subfolders";
        c.Run();
        Assert(middle.Name == "O_only_subfolders" && middle.Attributes.Count == 0 && leaf.Name == "O1686" &&
            Count(c.Book) == 1, "A direct child folder with an operation does not qualify its parent");
        c.AddOperation(outer); c.Run();
        Assert(outer.Name == "O1686" && middle.Name == "O_only_subfolders" && leaf.Name == "O1687" &&
            Count(c.Book) == 2, "Parent and nested folder with direct operations follow tree order");

        c = new Case("empty_after_numbering", 3);
        empty = c.Groups[1];
        string id = empty.Attributes["NX_NUM_V1_ID"];
        empty.Members.Clear(); c.Delete(0); c.Add("O_next");
        c.Run(); c.Names("O1687", "O1686", "O1688");
        Assert(empty.Attributes["NX_NUM_V1_ID"] == id && Field(Record(c.Book, 1687), "Id") == id &&
            Field(Record(c.Book, 1687), "Note") == "", "Empty folder retains its assignment outside the free pool");
        c.AddOperation(empty); c.Run(); c.Names("O1686", "O1687", "O1688");

        c = new Case("empty_name_collision", 0);
        c.Add("O1686", false); c.Add("O_next"); c.Run(); c.Names("O1686", "O1687");
        Assert(Count(c.Book) == 1, "Empty name is occupied but consumes no record");
    }

    static void CheckSetup()
    {
        Case c = new Case("optional", 0);
        c.Add("O_first"); File.Delete(c.Book);
        string original = File.ReadAllText(c.Ini);
        NXMessageBox.Answer = 2;
        Assert(c.Choose(c.Folder) == null && !File.Exists(c.Book), "No means no");
        NXMessageBox.Answer = 1;
        Assert(c.Choose(null) == null && !File.Exists(c.Book) && File.ReadAllText(c.Ini) == original, "Cancel folder");
        c.Names("O_first");
        c.Choose(c.Folder); c.Names("O1686");
        Assert(Count(c.Book) == 1 && File.ReadAllText(c.Ini) == original, "Create with existing INI");
        int questions = NXMessageBox.Questions;
        c.Run(); Assert(NXMessageBox.Questions == questions, "No second setup");

        c = new Case("fresh", 0);
        c.Add("O_first"); File.Delete(c.Book); File.Delete(c.Ini);
        NXOpenUI.NXInputBox.Answers.Enqueue("");
        Assert(c.Choose(c.Folder) == null && !File.Exists(c.Ini), "Cancel range");
        NXOpenUI.NXInputBox.Answers.Enqueue("5001-5000");
        NXOpenUI.NXInputBox.Answers.Enqueue("0-2000");
        NXOpenUI.NXInputBox.Answers.Enqueue("5000 – 5999");
        string folder = Directory.CreateDirectory(Path.Combine(c.Folder, "Папка реестра")).FullName;
        string target = Path.Combine(folder, "NX_Numbering_Register_v1.0.xlsx");
        c.Choose(folder); c.Names("O5000");
        Assert(Count(target) == 1 && File.ReadAllText(c.Ini).Contains("RegistryFile=" + target), "First setup");
        c.Add("O_new"); c.Run(); c.Names("O5000", "O5001");
        Assert(Count(target) == 2, "First setup persisted");

        foreach (char separator in new char[] { '-', '–', '—' })
        {
            c = new Case("range_" + (int)separator, 0);
            c.Add("O_first"); File.Delete(c.Book); File.Delete(c.Ini);
            NXOpenUI.NXInputBox.Answers.Enqueue("5000--5999");
            NXOpenUI.NXInputBox.Answers.Enqueue("  5123 " + separator + " 5999  ");
            c.Choose(c.Folder);
            c.Names("O5123");
            Assert(NXOpenUI.NXInputBox.Answers.Count == 0 && File.ReadAllText(c.Ini).Contains("EndNumber=5999"),
                "Reject duplicate separators, accept each supported dash");
        }

        c = new Case("relocate", 0);
        c.Add("O_first"); File.Delete(c.Book);
        original = "; Сохранить = всё\r\n[Numbering]\r\nPrefix=O\r\nStartNumber=5700\r\nEndNumber=5800\r\n  registryFILE =  Моя книга.xlsx  \r\n";
        File.WriteAllText(c.Ini, original, new System.Text.UTF8Encoding(true));
        folder = Directory.CreateDirectory(Path.Combine(c.Folder, "Реестры = 2")).FullName;
        target = Path.Combine(folder, "Моя книга.xlsx");
        c.Choose(folder); c.Names("O5700");
        Assert(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(c.Ini)) ==
            "\uFEFF" + original.Replace("Моя книга.xlsx", target), "Preserve existing settings and formatting");
        c.Run(); Assert(Count(target) == 1, "Persisted relocated path");

        foreach (string suffix in new string[] { "", ".bak", ".lock" })
        {
            c = new Case("existing" + suffix, 0); c.Add("O_first"); File.Delete(c.Book);
            folder = Directory.CreateDirectory(Path.Combine(c.Folder, "other")).FullName;
            target = Path.Combine(folder, "register.xlsx");
            File.WriteAllText(target + suffix, "keep");
            original = File.ReadAllText(c.Ini);
            bool failed = false;
            try { c.Choose(folder); } catch (Exception ex) { failed = ex.Message.Contains("Ничего не заменено"); }
            Assert(failed && File.ReadAllText(target + suffix) == "keep" && File.ReadAllText(c.Ini) == original &&
                Directory.GetFiles(folder).Length == 1, "Do not replace history " + suffix);
            c.Names("O_first");
        }

        c = new Case("concurrent", 0); c.Add("O_first"); File.Delete(c.Book);
        bool rejected = false;
        try
        {
            NX_Number_Program_Folders.Execute(c.Session, c.Part, c.Ini, delegate {
                File.AppendAllText(c.Ini, "; external change"); return c.Folder;
            });
        }
        catch (IOException ex) { rejected = ex.Message.Contains("изменены другим"); }
        Assert(rejected && !File.Exists(c.Book) && File.ReadAllText(c.Ini).EndsWith("; external change"), "Concurrent INI edit");
        c.Names("O_first");

        c = new Case("recovery", 1);
        File.Delete(c.Book);
        folder = Directory.CreateDirectory(Path.Combine(c.Folder, "other")).FullName;
        target = Path.Combine(folder, "register.xlsx");
        Assert(c.Choose(folder).Contains("для восстановления") && Count(target) == 0, "Recovery scaffold only");
        c.Names("O1686");
        rejected = false;
        try { c.Run(); } catch (Exception ex) { rejected = ex.Message.Contains("восстановите"); }
        Assert(rejected && Count(target) == 0, "No reallocation of missing history");
    }
}
