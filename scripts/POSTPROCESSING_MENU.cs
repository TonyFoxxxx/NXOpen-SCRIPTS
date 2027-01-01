// NX_Postprocess_To_Machine_V2.02.cs
// SCRIPT_VERSION: V2.02
// Shared WebView2 controller, MCS comparison by NX identity and cancellable folder discovery.
// Optional numbering, tool descriptions and operation Zmin.
// Cycle Zmin uses verified local FBM depths; actual CL rotary axes are preserved.
// Modal-aware work-offset repeats; per-post retract profiles and copyable errors.
// Description behavior: NX_Tool_D_To_Description; Zmin behavior: NX_Operation_Zmin.
// Preserve NC processing, modal validation, output paths and other INI settings.
// Siemens NX / Designcenter, Windows. C# journal with an external INI.
// Keep NX_Postprocess_To_Machine.ini next to this journal.
// v1.21 | 2026-09-25: restore external-drive picker and volume checks.
// Discovery runs only when the dedicated button is clicked.
// Keep the NX folder tree, O-only output and explicit Output action.
// v1.20 | 2026-09-25: NX-order folder tree, cascading branch checkboxes;
// structural parents select programs but are never posted. Output O-folders only.
// Nested O-programs own their operations, preventing duplicate output.
// v1.19 | 2026-09-25: remove the external-drive button and discovery code.
// Select any available drive through the ordinary folder browser.
// No device enumeration or device-identity queries before/during output.
// v1.18 | 2026-09-25: choose O-prefixed program folders with checkboxes;
// explicit Output button after destination selection. Show original errors
// without NXMessageBox, including operation stage; no diagnostic files.
// v1.17 | 2026-09-25: remove compile-time DriveInfo/DriveType dependency.
// Enumerate volumes and read drive kind/free space with built-in Windows APIs.
// v1.16 | 2026-09-25: external-drive picker, refresh, USB Fixed disks;
// recheck volume identity before posting and each publish. INI unchanged.
// v1.15 | 2026-09-24: inspect inherited MCS per output program before posting;
// red Yes/No confirmation for mixed or unreadable MCS, default No.
// v1.14 | 2026-09-24: embedded folded-hands image on the acknowledgement
// button; no dependence on emoji fonts, no icon files or runtime downloads.
// v1.13 | 2026-09-24: ASCII-only source; Unicode escapes preserve Russian UI
// text, emoji and diameter symbols across NX journal source encodings.
// Do not convert these escapes to raw Unicode when editing this journal.
// v1.12 | 2026-09-24: allow continuation for every diameter check error;
// red error window, green acknowledgement button and red continuation button.
// No reports; only requested NC/BIN outputs persist. Temporary staging is cleaned.
// v1.11 | 2026-09-24: optional continuation for zero tool diameter settings.
// v1.10 | 2026-09-24: add the requested emoji to the acknowledgement button.
// v1.9 | 2026-09-24: check all project tool name diameters against NX settings;
// mismatches stop before posting, with a single acknowledgement button.
// v1.8 | 2026-09-24: separate fixed O prefix and digits-only number fields.
// v1.7 | 2026-09-24: remember the manual output folder, show its path, reuse it.
// v1.6 | 2026-09-24: folders/selected operations, manual O numbers, local folder
// picker, fixed BIN size, optional remembered project copy, no output backups.
// v1.4 | 2026-09-22: explicit char[] for TrimEnd avoids params-collection
// overload binding in NX journal compilers. INI format is unchanged.
// v1.3: INI controls machine roots, explicit destinations, posts, extensions
// Read on each launch or with the Reload button.
// Relative paths are resolved against the INI directory; no CWD fallback.
// Save post-path edits to the same INI after explicit confirmation in the UI.
// Choose whole O-prefixed program folders in the opening checklist.
// Project copy is optional. Only O-header digits change when explicitly assigned.
// Existing outputs require confirmation; replacements do NOT receive backups.
// No report files or persistent result folders; transient staging is removed.
// A post that emits extra NC sidecars is stopped before publishing.
// Last manual folder and project-copy checkbox are saved per Windows user.
// No direct WinForms/Drawing/Crypto references; supports NX's .NET 10 compiler.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using IOPath = System.IO.Path;

#if !NX_POST_CORE_ONLY
using NXOpen;
using NXOpen.UF;
using NXOpen.Utilities;
using CamSetup = NXOpen.CAM.CAMSetup;
using CamObject = NXOpen.CAM.CAMObject;
using NCGroup = NXOpen.CAM.NCGroup;

public class NX_Postprocess_To_Machine
{
    private static Session session;

    public static void Main(string[] args)
    {
        bool published = false;
        List<OutputCopy> copies = new List<OutputCopy>();
        object owner = null;
        string stage = "\u041E\u0442\u043A\u0440\u044B\u0442\u0438\u0435 CAM-\u043F\u0440\u043E\u0435\u043A\u0442\u0430";
        try
        {
            session = Session.GetSession();
            Part work = session.Parts.Work;
            if (work == null) throw new InvalidOperationException("\u041E\u0442\u043A\u0440\u043E\u0439\u0442\u0435 CAM-\u043F\u0440\u043E\u0435\u043A\u0442.");
            CamSetup setup = work.CAMSetup;
            if (setup == null) throw new InvalidOperationException("\u0412 \u043F\u0440\u043E\u0435\u043A\u0442\u0435 \u043D\u0435\u0442 CAM-\u043E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u0438.");
            stage = "\u041F\u043E\u0434\u0433\u043E\u0442\u043E\u0432\u043A\u0430 \u043E\u043A\u043E\u043D \u0441\u043A\u0440\u0438\u043F\u0442\u0430";
            OperationSelectionSnapshot selectedOperations = OperationSelectionSnapshot.Capture();
            ZminSelectionSnapshot zminSelection = ZminSelectionSnapshot.Capture(session, work);
            owner = RuntimeForms.CreateOwner();
            stage = "\u041C\u0435\u043D\u044E WebView2";
            var menu = new PostWebPanel(setup, setup.GetRoot(CamSetup.View.ProgramOrder), selectedOperations,
                RouterConfig.ForJournal(session.ExecutingJournal), work.FullPath, GetNXEnvironment);
            if (!menu.Run(owner)) return;
            List<ProgramJob> jobs = menu.Jobs;
            PostDefinition[] programPosts = menu.Posts;
            MachineChoice choice = menu.Choice;
            string projectFile = menu.ProjectFile, projectDirectory = menu.ProjectDirectory;
            bool numberOperations=menu.NumberOperations, updateDescriptions=menu.UpdateDescriptions,
                includeToolNumbers=menu.IncludeToolNumbers, addZmin=menu.AddZmin;
            stage = "\u041F\u043E\u0434\u0433\u043E\u0442\u043E\u0432\u043A\u0430 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439, \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432 \u0438 \u0432\u044B\u0432\u043E\u0434 \u0423\u041F/BIN";
            string message = PostPreparation.Run(session, work, jobs, numberOperations, updateDescriptions, includeToolNumbers, addZmin, zminSelection,
                delegate { return PostprocessPrograms(setup, jobs, programPosts, choice, projectFile, projectDirectory, owner, copies, ref published); },
                delegate { return published; });
            stage = "\u041F\u043E\u043A\u0430\u0437 \u0440\u0435\u0437\u0443\u043B\u044C\u0442\u0430\u0442\u0430 \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u044F";
            if (message != null)
                RuntimeForms.Message(owner, message, ScriptInfo.WindowTitle("\u0420\u0435\u0437\u0443\u043B\u044C\u0442\u0430\u0442"), "OK", "Information", "Button1");
        }
        catch (Exception ex)
        {
            string text = (published ? "\u0424\u0430\u0439\u043B\u044B \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u044B, \u043D\u043E \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u0435 \u0441\u043A\u0440\u0438\u043F\u0442\u0430 \u0432\u044B\u0437\u0432\u0430\u043B\u043E \u043E\u0448\u0438\u0431\u043A\u0443.\u000A\u000A" : "\u041F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u0438\u0440\u043E\u0432\u0430\u043D\u0438\u0435 \u043D\u0435 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u043E.\u000A\u000A") + "\u042D\u0442\u0430\u043F: " + stage + "\n\n" + RuntimeForms.ErrorDetails(ex);
            string saved = PostFiles.SavedCopiesDescription(copies);
            text += saved.Length > 0 ? "\u000A\u000A\u0423\u0436\u0435 \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u043E (\u043A\u043E\u043F\u0438\u0438 \u043E\u0441\u0442\u0430\u0432\u043B\u0435\u043D\u044B):\u000A" + saved : "\u000A\u000A\u0412 \u043A\u043E\u043D\u0435\u0447\u043D\u044B\u0435 \u043F\u0430\u043F\u043A\u0438 \u0432\u044B\u0432\u043E\u0434\u0430 \u043D\u0438\u0447\u0435\u0433\u043E \u043D\u0435 \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u043E.";
            RuntimeForms.ReportFailure(owner, text, ScriptInfo.WindowTitle("\u041E\u0448\u0438\u0431\u043A\u0430"), ex);
        }
        finally { session=null; try { RuntimeForms.ReleaseOwner(owner); } catch { } }
    }

    // The complete output phase owns its temporary directory and always removes it.
    // Only the requested NC/BIN outputs are published; no reports are written.
    internal static string PostprocessPrograms(CamSetup setup, List<ProgramJob> jobs, PostDefinition[] posts,
        MachineChoice choice, string projectFile, string projectDirectory, object owner,
        List<OutputCopy> copies, ref bool published)
    {
        string workingDirectory = null;
        Exception processingError = null;
        List<PreparedOutput> prepared = new List<PreparedOutput>();
        try
        {
            if (choice.ExternalDrive != null) choice.ExternalDrive.EnsurePresent();
            string machineDirectory = choice.Target.DirectoryPath;
            ProgramPostAssignments.Validate(posts, jobs.Count);
            if (choice.ProgramNames == null || choice.ProgramNames.Length != jobs.Count ||
                choice.ProgramExtensions == null || choice.ProgramExtensions.Length != jobs.Count)
                throw new InvalidOperationException("\u0421\u043F\u0438\u0441\u043E\u043A \u0438\u043C\u0451\u043D \u0438\u043B\u0438 \u0440\u0430\u0441\u0448\u0438\u0440\u0435\u043D\u0438\u0439 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043A\u043E\u043B\u0438\u0447\u0435\u0441\u0442\u0432\u0443 \u0423\u041F.");
            string[] extensions = new string[jobs.Count];
            for (int i = 0; i < extensions.Length; i++) extensions[i] = PostFiles.Extension(choice.ProgramExtensions[i]);
            List<string> names = new List<string>(choice.ProgramNames);
            string[][] callTargets = ProgramCallChain.Targets(choice.ProgramNames, choice.ProgramCallOrder);
            WorkOffsetPrograms.Validate(choice.WorkOffsets);
            if (choice.SaveToProject) projectDirectory = PostFiles.ProjectDirectory(projectFile);
            // Validate ALL target names, including project/BIN collisions, before invoking NX.
            HashSet<string> destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Count; i++)
            {
                string fileName = names[i] + extensions[i];
                PostFiles.ValidateLeaf(fileName);
                if (choice.BinMode != FanucBinMode.Off && String.Equals(fileName, FanucBin.FileName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("\u0418\u043C\u044F \u0442\u0435\u043A\u0441\u0442\u043E\u0432\u043E\u0439 \u0423\u041F \u0441\u043E\u0432\u043F\u0430\u0434\u0430\u0435\u0442 \u0441 FANUCPRG.BIN. \u0418\u0437\u043C\u0435\u043D\u0438\u0442\u0435 \u0438\u043C\u044F/\u0440\u0430\u0441\u0448\u0438\u0440\u0435\u043D\u0438\u0435.");
                foreach (OutputCopy copy in PostFiles.CreateCopies(projectFile, machineDirectory, fileName, choice.SaveToProject))
                    if (!destinations.Add(copy.Destination)) throw new InvalidOperationException("\u041F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F \u043F\u0443\u0442\u044C \u0440\u0435\u0437\u0443\u043B\u044C\u0442\u0430\u0442\u0430: " + copy.Destination);
            }
            workingDirectory = PostFiles.NewTemporaryDirectory();
            List<FanucProgram> incoming = new List<FanucProgram>();
            // Whole groups remain whole; partial jobs pass ONLY the selected operations.
            // If any post or validation fails, no destination has been touched.
            for (int i = 0; i < jobs.Count; i++)
            {
                ProgramJob job = jobs[i]; PostDefinition post = posts[i];
                string name = names[i], fileName = name + extensions[i];
                string directory = IOPath.Combine(workingDirectory, (i + 1).ToString("D3", CultureInfo.InvariantCulture) + "_" + name);
                Directory.CreateDirectory(directory);
                string generated = IOPath.Combine(directory, fileName);
                setup.PostprocessWithPostprocessor(job.Objects.ToArray(), post.EventFile, post.DefinitionFile, generated,
                    choice.Units, CamSetup.PostprocessSettingsOutputWarning.No, CamSetup.PostprocessSettingsReviewTool.Off);
                PostFiles.ValidateOutput(directory, generated);
                if (choice.AssignNames || job.OutputName != null) ProgramNames.AssignNumber(generated, name);
                WorkOffsetPrograms.Apply(generated, name, choice.WorkOffsets, posts[i]);
                if (callTargets != null) ProgramCallChain.Apply(generated, name, callTargets[i]);
                if (choice.ExternalDrive != null) choice.ExternalDrive.EnsurePresent();
                PreparedOutput item = new PreparedOutput(generated, PostFiles.CreateCopies(projectFile, machineDirectory, fileName, choice.SaveToProject));
                PostFiles.SnapshotCopies(item.Copies); prepared.Add(item); copies.AddRange(item.Copies);
                if (choice.BinMode != FanucBinMode.Off) incoming.Add(FanucBin.FromNc(generated, name));
            }
            if (choice.BinMode != FanucBinMode.Off)
            {
                // Detect duplicate O numbers before reading any old image.
                FanucBin.Combine(null, incoming);
                List<OutputCopy> binCopies = PostFiles.CreateCopies(projectFile, machineDirectory, FanucBin.FileName, choice.SaveToProject);
                if (choice.ExternalDrive != null) choice.ExternalDrive.EnsurePresent();
                PostFiles.SnapshotCopies(binCopies);
                string binDirectory = IOPath.Combine(workingDirectory, "BIN"); Directory.CreateDirectory(binDirectory);
                for (int i = 0; i < binCopies.Count; i++)
                {
                    if (choice.ExternalDrive != null) choice.ExternalDrive.EnsurePresent();
                    OutputCopy copy = binCopies[i];
                    FanucImage existing = choice.BinMode == FanucBinMode.Merge && copy.Approved.Exists ? FanucBin.Read(copy.Destination) : null;
                    FanucImage combined = FanucBin.Combine(existing, incoming);
                    string candidate = IOPath.Combine(binDirectory, (i + 1).ToString(CultureInfo.InvariantCulture) + "_" + FanucBin.FileName);
                    FanucBin.Write(candidate, combined, choice.BinSizeMB);
                    if (!copy.Approved.Matches(FileSnapshot.Read(copy.Destination)))
                        throw new IOException("BIN \u0438\u0437\u043C\u0435\u043D\u0438\u043B\u0441\u044F \u0432\u043E \u0432\u0440\u0435\u043C\u044F \u043F\u043E\u0434\u0433\u043E\u0442\u043E\u0432\u043A\u0438. \u041F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A:\u000A" + copy.Destination);
                    List<OutputCopy> one = new List<OutputCopy>(); one.Add(copy);
                    prepared.Add(new PreparedOutput(candidate, one)); copies.Add(copy);
                }
            }
            List<string> conflicts = new List<string>();
            foreach (OutputCopy copy in copies) if (copy.Approved.Exists) conflicts.Add(copy.Destination);
            string binSummary = choice.BinMode == FanucBinMode.Off ? "BIN: \u0432\u044B\u043A\u043B\u044E\u0447\u0435\u043D" :
                (choice.BinMode == FanucBinMode.Merge ? "BIN: \u0434\u043E\u0431\u0430\u0432\u043B\u0435\u043D\u0438\u0435/\u043E\u0431\u043D\u043E\u0432\u043B\u0435\u043D\u0438\u0435; \u043E\u0441\u0442\u0430\u043B\u044C\u043D\u044B\u0435 \u0423\u041F \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u044B" : "BIN: \u043D\u043E\u0432\u044B\u0439 \u043A\u043E\u043D\u0442\u0435\u0439\u043D\u0435\u0440 \u0422\u041E\u041B\u042C\u041A\u041E \u0438\u0437 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0445 \u0423\u041F");
            if (choice.BinMode != FanucBinMode.Off)
                binSummary += "\u000A\u0420\u0430\u0437\u043C\u0435\u0440 \u0423\u041F \u0432 BIN: " + choice.BinSizeMB + " \u041C\u0411; \u0444\u0430\u0439\u043B: " + FanucBin.FileLengthForMB(choice.BinSizeMB).ToString("N0", CultureInfo.CurrentCulture) + " \u0431\u0430\u0439\u0442";
            if (conflicts.Count > 0)
            {
                int shown = Math.Min(12, conflicts.Count);
                string list = String.Join("\n", conflicts.GetRange(0, shown).ToArray());
                if (shown < conflicts.Count) list += "\u000A... \u0438 \u0435\u0449\u0451 " + (conflicts.Count - shown) + " \u0444\u0430\u0439\u043B\u043E\u0432.";
                string question = "\u0423\u0436\u0435 \u0441\u0443\u0449\u0435\u0441\u0442\u0432\u0443\u044E\u0442 \u0444\u0430\u0439\u043B\u044B:\u000A" + list + "\n\n" + binSummary;
                if (choice.BinMode == FanucBinMode.New)
                    question += "\u000A\u0412\u041D\u0418\u041C\u0410\u041D\u0418\u0415: \u0434\u0440\u0443\u0433\u0438\u0435 \u0423\u041F \u0438\u0437 \u0441\u0442\u0430\u0440\u043E\u0433\u043E BIN \u0431\u0443\u0434\u0443\u0442 \u0443\u0434\u0430\u043B\u0435\u043D\u044B. \u0420\u0435\u0437\u0435\u0440\u0432\u043D\u043E\u0439 \u043A\u043E\u043F\u0438\u0438 \u043D\u0435 \u0431\u0443\u0434\u0435\u0442.";
                if (choice.BinMode == FanucBinMode.Merge)
                    question += "\u000A\u0421\u043E\u0432\u043F\u0430\u0434\u0430\u044E\u0449\u0438\u0435 \u043D\u043E\u043C\u0435\u0440\u0430 O \u0431\u0443\u0434\u0443\u0442 \u0437\u0430\u043C\u0435\u043D\u0435\u043D\u044B \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u043C\u0438 \u0423\u041F.";
                question += "\u000A\u000A\u0417\u0430\u043C\u0435\u043D\u0438\u0442\u044C \u0411\u0415\u0417 \u0440\u0435\u0437\u0435\u0440\u0432\u043D\u044B\u0445 \u043A\u043E\u043F\u0438\u0439?";
                if (RuntimeForms.Message(owner, question, ScriptInfo.WindowTitle("\u0421\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u0435"), "YesNo", "Question", "Button2") != "Yes") return null;
            }
            if (choice.ExternalDrive != null) choice.ExternalDrive.EnsurePresent();
            // Check the complete batch before the first write; every individual copy rechecks.
            foreach (OutputCopy copy in copies)
                if (!copy.Approved.Matches(FileSnapshot.Read(copy.Destination)))
                    throw new IOException("\u0424\u0430\u0439\u043B \u0438\u0437\u043C\u0435\u043D\u0438\u043B\u0441\u044F \u043F\u043E\u0441\u043B\u0435 \u043F\u043E\u0434\u0433\u043E\u0442\u043E\u0432\u043A\u0438. \u041F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A:\u000A" + copy.Destination);
            foreach (PreparedOutput item in prepared) PostFiles.PublishCopies(item.Source, item.Copies, choice.ExternalDrive);
            published = true;
            string message = "\u0421\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u043E \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C: " + jobs.Count + "\n" + String.Join(", ", names.ToArray()) +
                "\u000A\u000A\u041A\u043E\u043F\u0438\u044F \u0443 \u043F\u0440\u043E\u0435\u043A\u0442\u0430: " + (choice.SaveToProject ? projectDirectory : "\u043E\u0442\u043A\u043B\u044E\u0447\u0435\u043D\u0430") + "\u000A\u041F\u0430\u043F\u043A\u0430 \u0432\u044B\u0432\u043E\u0434\u0430: " + machineDirectory + "\n\n" + binSummary;
            message += "\n\n" + ProgramPostAssignments.Describe(choice.ProgramNames, posts, extensions);
            message += "\n\n" + WorkOffsetPrograms.Describe(choice.WorkOffsets);
            if (choice.ProgramCallOrder != null)
                message += "\n\n\u041F\u043E\u0440\u044F\u0434\u043E\u043A \u0432\u044B\u0437\u043E\u0432\u043E\u0432: " + ProgramCallChain.Describe(choice.ProgramNames, choice.ProgramCallOrder) +
                    "\n\u0417\u0430\u043F\u0443\u0441\u043A\u0430\u0442\u044C \u0441 " + choice.ProgramNames[choice.ProgramCallOrder[0]] + ".";
            return message;
        }
        catch (Exception ex) { processingError = ex; throw; }
        finally
        {
            try { PostFiles.DeleteTemporaryDirectory(workingDirectory); }
            catch (Exception cleanupError)
            {
                string message = "\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0443\u0434\u0430\u043B\u0438\u0442\u044C \u0432\u0440\u0435\u043C\u0435\u043D\u043D\u044B\u0435 \u0440\u0430\u0431\u043E\u0447\u0438\u0435 \u0444\u0430\u0439\u043B\u044B:\u000A" + workingDirectory + "\n\n" + cleanupError.Message;
                if (processingError != null) message = RuntimeForms.ActualMessage(processingError) + "\n\n" + message;
                throw new IOException(message, processingError ?? cleanupError);
            }
        }
    }

    private static string GetNXEnvironment(string name)
    {
        string value = null;
        try { value = session.GetEnvironmentVariableValue(name); }
        catch { /* Some variables are absent in an NX installation. */ }
        if (String.IsNullOrEmpty(value)) value = Environment.GetEnvironmentVariable(name);
        return value ?? "";
    }

    public static int GetUnloadOption(string dummy)
    {
        return (int)Session.LibraryUnloadOption.Immediately;
    }
}

internal sealed class ToolDiameterInspection
{
    internal const string MismatchMessage = "\u0412 \u043F\u0440\u043E\u0435\u043A\u0442\u0435 \u043F\u0440\u0438\u0441\u0443\u0442\u0441\u0442\u0432\u0443\u044E\u0442 \u0440\u0430\u0437\u043B\u0438\u0447\u0438\u044F \u0434\u0438\u0430\u043C\u0435\u0442\u0440\u043E\u0432 \u0432 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0438 \u0438 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0430\u0445 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430";
    internal readonly List<string> Differences = new List<string>();
    internal readonly List<string> ReadErrors = new List<string>();
    internal bool Passed { get { return Differences.Count == 0 && ReadErrors.Count == 0; } }
    internal string Message
    {
        get { return Differences.Count > 0 ? MismatchMessage : "\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0432\u0435\u0440\u0438\u0442\u044C \u0434\u0438\u0430\u043C\u0435\u0442\u0440\u044B \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432 \u043F\u0440\u043E\u0435\u043A\u0442\u0430"; }
    }
    internal string Details()
    {
        string text = String.Join("\r\n\r\n", Differences.ToArray());
        if (ReadErrors.Count > 0)
            text += (text.Length > 0 ? "\r\n\r\n" : "") + "\u041E\u0448\u0438\u0431\u043A\u0438 \u043F\u0440\u043E\u0432\u0435\u0440\u043A\u0438:\u000D\u000A" + String.Join("\r\n\r\n", ReadErrors.ToArray());
        return text;
    }
    internal static ToolDiameterInspection Inspect(CamSetup setup)
    {
        ToolDiameterInspection result = new ToolDiameterInspection();
        HashSet<Tag> seen = new HashSet<Tag>();
        UFSession uf = UFSession.GetUFSession();
        try
        {
            foreach (NCGroup group in setup.CAMGroupCollection)
            {
                NXOpen.CAM.Tool tool = group as NXOpen.CAM.Tool;
                if (tool == null || !seen.Add(tool.Tag)) continue;
                string name = "\u0418\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442 " + tool.Tag;
                try
                {
                    name = tool.Name;
                    double named;
                    if (!ToolDiameterNames.TryRead(name, out named)) continue;
                    double actual;
                    // Read the tool's own CAM diameter, never its holder, operation,
                    // display name or a builder default. UF lengths use part units.
                    uf.Param.AskDoubleValue(tool.Tag, UFConstants.UF_PARAM_TL_DIAMETER, out actual);
                    if (actual != 0 && !ToolDiameterNames.IsPositiveFinite(actual))
                        throw new InvalidOperationException("\u0412 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0430\u0445 \u043E\u0442\u0441\u0443\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043F\u043E\u043B\u043E\u0436\u0438\u0442\u0435\u043B\u044C\u043D\u044B\u0439 \u0434\u0438\u0430\u043C\u0435\u0442\u0440.");
                    if (actual == 0 || !ToolDiameterNames.Equal(named, actual))
                        result.Differences.Add(DisplayName(name) + "\u000D\u000A\u0412 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0438: " + ToolDiameterNames.Format(named) +
                            "; \u0432 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0430\u0445: " + ToolDiameterNames.Format(actual));
                }
                catch (Exception ex)
                {
                    // An unreadable or ambiguous diameter is never treated as a match.
                    result.ReadErrors.Add(DisplayName(name) + "\r\n" + RuntimeForms.ActualMessage(ex));
                }
            }
        }
        catch (Exception ex)
        { result.ReadErrors.Add("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C \u0432\u0441\u0435 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u044B \u043F\u0440\u043E\u0435\u043A\u0442\u0430: " + RuntimeForms.ActualMessage(ex)); }
        return result;
    }
    private static string DisplayName(string name)
    { return (name ?? "(\u0431\u0435\u0437 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u044F)").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0"); }
}

// Inspect the exact operation set of each output job. Only read NX objects;
// MCS identity comes from the nearest OrientGeometry, not its name or the WCS.
internal sealed class ProgramMcsInspection
{
    internal readonly List<ProgramMcsIssue> Issues = new List<ProgramMcsIssue>();
    internal bool Passed { get { return Issues.Count == 0; } }
    // One block per affected output program. The key is local to the block:
    // two NX objects can share a name, and display names can include separators.
    internal string[] ReportFields()
    {
        List<string> fields = new List<string>();
        foreach (ProgramMcsIssue issue in Issues)
        {
            fields.Add(issue.Program);
            fields.Add(issue.Folder);
            fields.Add(issue.ReadError ?? "");
            fields.Add(issue.Assignments.Count.ToString(CultureInfo.InvariantCulture));
            Dictionary<Tag, int> keys = new Dictionary<Tag, int>();
            foreach (ProgramMcsAssignment assignment in issue.Assignments)
            {
                string key = "";
                if (assignment.Error == null)
                {
                    int index;
                    if (!keys.TryGetValue(assignment.McsTag, out index))
                    {
                        index = keys.Count + 1;
                        keys.Add(assignment.McsTag, index);
                    }
                    key = index.ToString(CultureInfo.InvariantCulture);
                }
                fields.Add(assignment.OperationName);
                fields.Add(key);
                fields.Add(assignment.McsName ?? "");
                fields.Add(assignment.Error ?? "");
            }
        }
        return fields.ToArray();
    }

    internal static ProgramMcsInspection Inspect(List<ProgramJob> jobs)
    {
        ProgramMcsInspection result = new ProgramMcsInspection();
        foreach (ProgramJob job in jobs)
        {
            ProgramMcsIssue issue = new ProgramMcsIssue();
            issue.Program = Display(String.IsNullOrEmpty(job.OutputName) ? job.Group.Name : job.OutputName);
            issue.Folder = Display(String.IsNullOrEmpty(job.GroupPath) ? job.Group.Name : job.GroupPath);
            List<NXOpen.CAM.Operation> operations = new List<NXOpen.CAM.Operation>();
            HashSet<Tag> groups = new HashSet<Tag>(), seenOperations = new HashSet<Tag>();
            try
            {
                foreach (CamObject selected in job.Objects) Collect(selected, groups, seenOperations, operations);
                if (operations.Count == 0) throw new InvalidOperationException("\u0412 \u0432\u044B\u0432\u043E\u0434\u0438\u043C\u043E\u0439 \u0423\u041F \u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D\u043E \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439.");
            }
            catch (Exception ex) { issue.ReadError = RuntimeForms.ActualMessage(ex); }
            HashSet<Tag> identities = new HashSet<Tag>();
            bool unreadable = issue.ReadError != null;
            foreach (NXOpen.CAM.Operation operation in operations)
            {
                ProgramMcsAssignment assignment = new ProgramMcsAssignment();
                assignment.OperationName = "\u041E\u043F\u0435\u0440\u0430\u0446\u0438\u044F " + operation.Tag;
                try
                {
                    assignment.OperationName = Display(operation.Name);
                    NCGroup mcs = Resolve(operation);
                    assignment.McsTag = mcs.Tag;
                    assignment.McsName = Display(mcs.Name);
                    identities.Add(mcs.Tag);
                }
                catch (Exception ex) { assignment.Error = RuntimeForms.ActualMessage(ex); unreadable = true; }
                issue.Assignments.Add(assignment);
            }
            issue.Mixed = identities.Count > 1;
            if (issue.Mixed || unreadable) result.Issues.Add(issue);
        }
        return result;
    }
    private static void Collect(CamObject obj, HashSet<Tag> groups, HashSet<Tag> seenOperations,
        List<NXOpen.CAM.Operation> operations)
    {
        if (obj == null) throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C \u043E\u0431\u044A\u0435\u043A\u0442 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u044B.");
        NXOpen.CAM.Operation operation = obj as NXOpen.CAM.Operation;
        if (operation != null)
        {
            if (seenOperations.Add(operation.Tag)) operations.Add(operation);
            return;
        }
        NCGroup group = obj as NCGroup;
        if (group == null) throw new InvalidOperationException("\u041D\u0435\u0438\u0437\u0432\u0435\u0441\u0442\u043D\u044B\u0439 \u043E\u0431\u044A\u0435\u043A\u0442 \u0432 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u043D\u043E\u0439 \u043F\u0430\u043F\u043A\u0435: " + Display(obj.Name));
        if (!groups.Add(group.Tag)) throw new InvalidOperationException("\u041F\u043E\u0432\u0442\u043E\u0440\u043D\u0430\u044F \u0438\u043B\u0438 \u0446\u0438\u043A\u043B\u0438\u0447\u0435\u0441\u043A\u0430\u044F \u0441\u0441\u044B\u043B\u043A\u0430 \u0432 \u0434\u0435\u0440\u0435\u0432\u0435 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C.");
        foreach (CamObject member in group.GetMembers()) Collect(member, groups, seenOperations, operations);
    }
    private static NCGroup Resolve(NXOpen.CAM.Operation operation)
    {
        NCGroup group = operation.GetParent(CamSetup.View.Geometry);
        HashSet<Tag> seen = new HashSet<Tag>();
        while (group != null && group.Tag != Tag.Null)
        {
            if (!seen.Add(group.Tag)) throw new InvalidOperationException("\u0426\u0438\u043A\u043B\u0438\u0447\u0435\u0441\u043A\u0430\u044F \u0441\u0441\u044B\u043B\u043A\u0430 \u0432 \u0434\u0435\u0440\u0435\u0432\u0435 \u0433\u0435\u043E\u043C\u0435\u0442\u0440\u0438\u0438.");
            if (group is NXOpen.CAM.OrientGeometry) return group;
            group = group.GetParent();
        }
        throw new InvalidOperationException("MCS \u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D\u0430 \u0432 \u0432\u0435\u0442\u043A\u0435 \u0433\u0435\u043E\u043C\u0435\u0442\u0440\u0438\u0438 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438.");
    }
    private static string Display(string name)
    { return (name ?? "(\u0431\u0435\u0437 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u044F)").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0"); }
}

internal sealed class ProgramMcsIssue
{
    internal string Program, Folder, ReadError;
    internal bool Mixed;
    internal readonly List<ProgramMcsAssignment> Assignments = new List<ProgramMcsAssignment>();
}

internal sealed class ProgramMcsAssignment
{
    internal string OperationName, McsName, Error;
    internal Tag McsTag;
}

internal sealed class ProgramJob
{
    public NCGroup Group;
    public string GroupPath;
    public string OutputName; // Set only after accepting the selected-operation names dialog.
    public bool WholeGroup;
    public readonly List<CamObject> Objects = new List<CamObject>();
    public string SelectionDescription()
    {
        if (WholeGroup) return "\u041F\u0430\u043F\u043A\u0430 \u0446\u0435\u043B\u0438\u043A\u043E\u043C";
        List<string> names = new List<string>();
        foreach (CamObject operation in Objects) names.Add(operation.Name);
        return "\u0422\u043E\u043B\u044C\u043A\u043E \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 (" + Objects.Count + "): " + String.Join(", ", names.ToArray());
    }
}

internal sealed class OperationSelectionSnapshot
{
    private Tag[] tags = new Tag[0];
    private Exception readError;

    internal static OperationSelectionSnapshot Capture()
    {
        OperationSelectionSnapshot snapshot = new OperationSelectionSnapshot();
        try
        {
            // Read the Operation Navigator before opening any modal script window.
            int count; Tag[] selected;
            UFSession.GetUFSession().UiOnt.AskSelectedNodes(out count, out selected);
            if (count < 0 || (count > 0 && (selected == null || selected.Length != count)))
                throw new InvalidOperationException("NX \u0432\u0435\u0440\u043D\u0443\u043B \u043D\u0435\u043F\u043E\u043B\u043D\u044B\u0439 \u0441\u043F\u0438\u0441\u043E\u043A \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0445 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439.");
            if (count > 0) snapshot.tags = (Tag[])selected.Clone();
        }
        catch (Exception ex) { snapshot.readError = ex; }
        // A selection-read failure must not prevent the normal folder-output mode.
        return snapshot;
    }

    internal List<ProgramJob> BuildJobs(NCGroup root)
    {
        if (readError != null)
            throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C \u0432\u044B\u0434\u0435\u043B\u0435\u043D\u0438\u0435 \u0432 \u043D\u0430\u0432\u0438\u0433\u0430\u0442\u043E\u0440\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439 NX.\n" + RuntimeForms.ActualMessage(readError), readError);
        if (tags.Length == 0)
            throw new InvalidOperationException("\u041E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u043D\u0435 \u0432\u044B\u0434\u0435\u043B\u0435\u043D\u044B. \u0417\u0430\u043A\u0440\u043E\u0439\u0442\u0435 \u0441\u043A\u0440\u0438\u043F\u0442, \u0432\u044B\u0434\u0435\u043B\u0438\u0442\u0435 \u043D\u0443\u0436\u043D\u044B\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u0432 \u043D\u0430\u0432\u0438\u0433\u0430\u0442\u043E\u0440\u0435 NX \u0438 \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u0435 \u0441\u043A\u0440\u0438\u043F\u0442 \u0441\u043D\u043E\u0432\u0430.");
        foreach (Tag tag in tags)
            if (!(NXObjectManager.Get(tag) is NXOpen.CAM.Operation))
                throw new InvalidOperationException("\u0414\u043B\u044F \u044D\u0442\u043E\u0439 \u043A\u043D\u043E\u043F\u043A\u0438 \u0432\u044B\u0434\u0435\u043B\u0438\u0442\u0435 \u0442\u043E\u043B\u044C\u043A\u043E \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u0432 \u043D\u0430\u0432\u0438\u0433\u0430\u0442\u043E\u0440\u0435 NX. \u0412 \u0432\u044B\u0434\u0435\u043B\u0435\u043D\u0438\u0438 \u043F\u0440\u0438\u0441\u0443\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043F\u0430\u043F\u043A\u0430 \u0438\u043B\u0438 \u0434\u0440\u0443\u0433\u043E\u0439 \u043E\u0431\u044A\u0435\u043A\u0442.");
        // Retain the original grouping and NX Program Order, never expand a folder selection.
        return ProgramSelection.Build(root, tags);
    }
}

internal sealed class OperationNumbering
{
    private readonly List<NXOpen.CAM.Operation> operations = new List<NXOpen.CAM.Operation>();
    private readonly List<string> names = new List<string>();

    internal static OperationNumbering Plan(List<ProgramJob> jobs)
    {
        OperationNumbering result = new OperationNumbering();
        HashSet<Tag> seen = new HashSet<Tag>();
        foreach (ProgramJob job in jobs)
        {
            List<NXOpen.CAM.Operation> ordered = new List<NXOpen.CAM.Operation>();
            HashSet<Tag> groups = new HashSet<Tag>();
            foreach (CamObject obj in job.Objects) Collect(obj, ordered, groups);
            string numberFormat = ordered.Count <= 99 ? "D2" : "D3";
            for (int i = 0; i < ordered.Count; i++)
            {
                NXOpen.CAM.Operation operation = ordered[i];
                if (!seen.Add(operation.Tag)) throw new InvalidOperationException("\u041E\u043F\u0435\u0440\u0430\u0446\u0438\u044F \u043F\u043E\u043F\u0430\u043B\u0430 \u0432 \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u0432\u044B\u0432\u043E\u0434\u0438\u043C\u044B\u0445 \u0423\u041F: " + operation.Name);
                string original = operation.Name ?? "";
                string body = Regex.Replace(original, @"\A(?:[0-9]+_)+", "");
                if (body.Length == 0)
                {
                    Match numeric = Regex.Match(original, @"([0-9]+)_$");
                    body = numeric.Success ? numeric.Groups[1].Value : "\u041E\u043F\u0435\u0440\u0430\u0446\u0438\u044F";
                }
                string name = (i + 1).ToString(numberFormat, CultureInfo.InvariantCulture) + "_" + body;
                if (name == original) continue;
                result.operations.Add(operation); result.names.Add(name);
            }
        }
        return result;
    }
    private static void Collect(CamObject obj, List<NXOpen.CAM.Operation> result, HashSet<Tag> groups)
    {
        NXOpen.CAM.Operation operation = obj as NXOpen.CAM.Operation;
        if (operation != null) { result.Add(operation); return; }
        NCGroup group = obj as NCGroup;
        if (group == null) return;
        if (!groups.Add(group.Tag)) throw new InvalidOperationException("\u041F\u043E\u0432\u0442\u043E\u0440\u043D\u0430\u044F \u043F\u0430\u043F\u043A\u0430 \u043F\u0440\u0438 \u043D\u0443\u043C\u0435\u0440\u0430\u0446\u0438\u0438 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439: " + group.Name);
        foreach (CamObject member in group.GetMembers()) Collect(member, result, groups);
    }
    internal void Apply()
    {
        // Free old numbered names before assigning the new order, including swaps.
        string temporary = "NXRN_" + Guid.NewGuid().ToString("N").Substring(0, 16) + "_";
        for (int i = 0; i < operations.Count; i++) operations[i].SetName(temporary + i.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < operations.Count; i++)
        {
            operations[i].SetName(names[i]);
            if (!String.Equals(operations[i].Name, names[i], StringComparison.Ordinal))
                throw new InvalidOperationException("NX \u043D\u0435 \u043F\u0440\u0438\u043D\u044F\u043B \u0438\u043C\u044F \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u00AB" + names[i] + "\u00BB. \u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0441\u043E\u0432\u043F\u0430\u0434\u0430\u044E\u0449\u0438\u0435 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u044F.");
        }
    }
    internal static string Run(Session session, List<ProgramJob> jobs, bool enabled, Func<string> output, Func<bool> published)
    {
        if (!enabled) return output();
        OperationNumbering plan = Plan(jobs);
        if (plan.operations.Count == 0) return output();
        Session.UndoMarkId mark = session.SetUndoMark(Session.MarkVisibility.Visible, ScriptInfo.WindowTitle("\u041D\u0443\u043C\u0435\u0440\u0430\u0446\u0438\u044F \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439"));
        Exception processingError = null;
        try { plan.Apply(); return output(); }
        catch (Exception ex) { processingError = ex; throw; }
        finally
        {
            // Cancel/failure before any published NC file restores the exact NX names.
            // Successful (or partially published) output retains matching names and its undo mark.
            if (!published())
            {
                try { session.UndoToMark(mark, null); session.DeleteUndoMark(mark, null); }
                catch (Exception restoreError)
                {
                    throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0432\u043E\u0441\u0441\u0442\u0430\u043D\u043E\u0432\u0438\u0442\u044C \u0438\u043C\u0435\u043D\u0430 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439. \u0418\u0441\u043F\u043E\u043B\u044C\u0437\u0443\u0439\u0442\u0435 \u043E\u0442\u043C\u0435\u043D\u0443 \u0432 NX \u0438 \u043F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0434\u0435\u0440\u0435\u0432\u043E \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C.",
                        processingError == null ? restoreError : new AggregateException(processingError, restoreError));
                }
            }
        }
    }
}

// Integrated options retain the standalone Description and Zmin algorithms.
internal static class PostPreparation
{
    internal static string Run(Session session, Part part, List<ProgramJob> jobs,
        bool number, bool description, bool includeNumbers, bool zmin, ZminSelectionSnapshot selection,
        Func<string> output, Func<bool> published)
    {
        if (!description && !zmin) return OperationNumbering.Run(session, jobs, number, output, published);
        if (zmin) selection.Validate(session, part);
        Session.UndoMarkId mark = session.SetUndoMark(Session.MarkVisibility.Visible,
            ScriptInfo.WindowTitle("\u041F\u043E\u0434\u0433\u043E\u0442\u043E\u0432\u043A\u0430 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439 \u0438 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432"));
        Exception processingError = null;
        string report = "";
        try
        {
            if (description) report = ToolDescriptionUpdate.Run(session, part, includeNumbers) ?? "";
            if (number) OperationNumbering.Plan(jobs).Apply();
            if (zmin)
            {
                OperationZmin plan = OperationZmin.Prepare(part, selection);
                plan.Apply(session);
                report += (report.Length == 0 ? "" : "\n\n") + plan.Result();
            }
            string result = output();
            if (result != null && published() && report.Length > 0) result += "\n\n" + report;
            return result;
        }
        catch (Exception ex)
        {
            processingError = ex;
            if (published() && report.Length > 0)
                throw new InvalidOperationException(ex.Message + "\n\n" + report, ex);
            throw;
        }
        finally
        {
            if (!published())
            {
                try
                {
                    session.UndoToMark(mark, null);
                    session.DeleteUndoMark(mark, null);
                    UFSession.GetUFSession().UiOnt.Refresh();
                }
                catch (Exception restoreError)
                {
                    throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u043E\u043B\u043D\u043E\u0441\u0442\u044C\u044E \u043E\u0442\u043C\u0435\u043D\u0438\u0442\u044C \u043F\u043E\u0434\u0433\u043E\u0442\u043E\u0432\u043A\u0443. \u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0438\u043C\u0435\u043D\u0430 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439 \u0438 Description \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432 \u0438 \u0432\u044B\u043F\u043E\u043B\u043D\u0438\u0442\u0435 \u043E\u0442\u043C\u0435\u043D\u0443 \u0432 NX.",
                        processingError == null ? restoreError : new AggregateException(processingError, restoreError));
                }
            }
        }
    }
}

internal sealed class ZminSelectionSnapshot
{
    internal readonly List<NXOpen.CAM.Operation> Operations = new List<NXOpen.CAM.Operation>();
    internal string Scope;
    private Exception error;
    private Tag partTag;

    internal static ZminSelectionSnapshot Capture(Session session, Part part)
    {
        ZminSelectionSnapshot result = new ZminSelectionSnapshot();
        try
        {
            result.partTag = part.Tag;
            List<NXOpen.CAM.Operation> all = new List<NXOpen.CAM.Operation>();
            HashSet<Tag> operationTags = new HashSet<Tag>(), known = new HashSet<Tag>();
            foreach (NXOpen.CAM.Operation operation in part.CAMSetup.CAMOperationCollection)
            { all.Add(operation); operationTags.Add(operation.Tag); known.Add(operation.Tag); }
            foreach (NCGroup group in part.CAMSetup.CAMGroupCollection) known.Add(group.Tag);
            HashSet<Tag> selected = null;
            Exception navigatorError = null;
            try
            {
                int count; Tag[] tags;
                UFSession.GetUFSession().UiOnt.AskSelectedNodes(out count, out tags);
                if (count < 0 || count != (tags == null ? 0 : tags.Length))
                    throw new InvalidOperationException("NX \u0432\u0435\u0440\u043D\u0443\u043B \u043D\u0435\u043F\u043E\u043B\u043D\u044B\u0439 \u0441\u043F\u0438\u0441\u043E\u043A \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0445 \u0443\u0437\u043B\u043E\u0432.");
                if (count > 0)
                {
                    selected = new HashSet<Tag>(tags);
                    if (!selected.IsSubsetOf(known))
                        throw new InvalidOperationException("\u0412 \u0432\u044B\u0434\u0435\u043B\u0435\u043D\u0438\u0438 \u0435\u0441\u0442\u044C \u0443\u0437\u043B\u044B \u0434\u0440\u0443\u0433\u043E\u0433\u043E CAM-\u043F\u0440\u043E\u0435\u043A\u0442\u0430.");
                }
            }
            catch (Exception ex) { navigatorError = ex; selected = null; }
            if (selected == null)
            {
                selected = new HashSet<Tag>();
                Selection manager = UI.GetUI().SelectionManager;
                int count = manager.GetNumSelectedObjects();
                for (int i = 0; i < count; i++)
                {
                    TaggedObject obj = manager.GetSelectedTaggedObject(i);
                    selected.Add(obj.Tag);
                    if (obj is NXOpen.CAM.Operation && !operationTags.Contains(obj.Tag))
                        throw new InvalidOperationException("\u0412\u044B\u0434\u0435\u043B\u0435\u043D\u0430 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u044F \u0434\u0440\u0443\u0433\u043E\u0439 \u0434\u0435\u0442\u0430\u043B\u0438. \u041E\u0442\u043A\u0440\u043E\u0439\u0442\u0435 \u0435\u0451 CAM-\u043F\u0440\u043E\u0435\u043A\u0442.");
                }
                if (navigatorError != null && !selected.Overlaps(operationTags))
                    throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043D\u0430\u0434\u0451\u0436\u043D\u043E \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C \u0432\u044B\u0434\u0435\u043B\u0435\u043D\u0438\u0435 \u0432 \u043D\u0430\u0432\u0438\u0433\u0430\u0442\u043E\u0440\u0435.\n\u0412\u044B\u0434\u0435\u043B\u0438\u0442\u0435 \u043D\u0443\u0436\u043D\u044B\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A.\n\n" + navigatorError.Message, navigatorError);
            }
            if (selected.Count == 0)
            { result.Operations.AddRange(all); result.Scope = "\u0412\u0441\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u043F\u0440\u043E\u0435\u043A\u0442\u0430"; }
            else
            {
                foreach (NXOpen.CAM.Operation operation in all)
                    if (selected.Contains(operation.Tag)) result.Operations.Add(operation);
                if (result.Operations.Count == 0)
                    throw new InvalidOperationException("\u0412\u044B\u0434\u0435\u043B\u0435\u043D\u044B \u043F\u0430\u043F\u043A\u0438 \u0438\u043B\u0438 \u0434\u0440\u0443\u0433\u0438\u0435 \u043E\u0431\u044A\u0435\u043A\u0442\u044B, \u043D\u043E \u043D\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438.\n\n\u0412\u044B\u0434\u0435\u043B\u0438\u0442\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u043B\u0438\u0431\u043E \u043F\u043E\u043B\u043D\u043E\u0441\u0442\u044C\u044E \u0441\u043D\u0438\u043C\u0438\u0442\u0435 \u0432\u044B\u0434\u0435\u043B\u0435\u043D\u0438\u0435, \u0447\u0442\u043E\u0431\u044B \u043E\u0431\u0440\u0430\u0431\u043E\u0442\u0430\u0442\u044C \u0432\u0435\u0441\u044C \u043F\u0440\u043E\u0435\u043A\u0442.");
                result.Scope = "\u0412\u044B\u0434\u0435\u043B\u0435\u043D\u043D\u044B\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438";
            }
        }
        catch (Exception ex) { result.error = ex; }
        // A disabled option must not make its selection errors block ordinary posting.
        return result;
    }

    internal void Validate(Session session, Part part)
    {
        if (error != null) throw new InvalidOperationException("Zmin: " + error.Message, error);
        if (part.Tag != partTag || session.Parts.Work == null || session.Parts.Work.Tag != partTag
            || session.Parts.Display == null || session.Parts.Display.Tag != partTag)
            throw new InvalidOperationException("Zmin: CAM-\u043F\u0440\u043E\u0435\u043A\u0442 \u0434\u043E\u043B\u0436\u0435\u043D \u0431\u044B\u0442\u044C \u0440\u0430\u0431\u043E\u0447\u0435\u0439 \u0438 \u043E\u0442\u043E\u0431\u0440\u0430\u0436\u0430\u0435\u043C\u043E\u0439 \u0434\u0435\u0442\u0430\u043B\u044C\u044E.\n\u041E\u0442\u043A\u0440\u043E\u0439\u0442\u0435 \u0435\u0433\u043E \u0432 \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u043E\u043C \u043E\u043A\u043D\u0435 NX \u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A.");
    }
}

internal sealed class OperationZmin
{
    private sealed class Rename
    {
        internal NXOpen.CAM.Operation Operation;
        internal string Old, New, Temporary;
    }
    private readonly List<Rename> planned = new List<Rename>();
    private readonly List<string> skipped = new List<string>();
    private readonly List<CamObject> allObjects = new List<CamObject>();
    private string scope, refreshError;
    private int total, unchanged;

    internal static string NameWithZmin(string name, double value)
    {
        string body = ZminNames.BaseName(name);
        if (body.Length == 0) throw new InvalidOperationException("\u041F\u043E\u0441\u043B\u0435 \u0443\u0434\u0430\u043B\u0435\u043D\u0438\u044F \u0441\u0442\u0430\u0440\u043E\u0433\u043E \u0441\u0443\u0444\u0444\u0438\u043A\u0441\u0430 Z \u0438\u043C\u044F \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u043F\u0443\u0441\u0442\u043E\u0435.");
        string number = ZminGeometry.Finite(value).ToString("F4", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        if (number == "-0") number = "0";
        return body + "_Z" + number;
    }

    internal static OperationZmin Prepare(Part part, ZminSelectionSnapshot selection)
    {
        OperationZmin result = new OperationZmin();
        result.scope = selection.Scope; result.total = selection.Operations.Count;
        foreach (NXOpen.CAM.Operation op in part.CAMSetup.CAMOperationCollection) result.allObjects.Add(op);
        foreach (NCGroup group in part.CAMSetup.CAMGroupCollection) result.allObjects.Add(group);
        Dictionary<Tag, double[]> origins = new Dictionary<Tag, double[]>();
        Dictionary<Tag, string> frameErrors = new Dictionary<Tag, string>();
        foreach (NXOpen.CAM.Operation operation in selection.Operations)
        {
            string oldName = operation.Name;
            try
            {
                if (!operation.AskPathExists()) throw new InvalidOperationException("\u041D\u0435\u0442 \u0440\u0430\u0441\u0441\u0447\u0438\u0442\u0430\u043D\u043D\u043E\u0439 \u0442\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u0438.");
                if (operation.GetStatus().ToString() == "Regen")
                    throw new InvalidOperationException("\u0422\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u044F \u0443\u0441\u0442\u0430\u0440\u0435\u043B\u0430: \u0442\u0440\u0435\u0431\u0443\u0435\u0442\u0441\u044F \u043F\u0435\u0440\u0435\u0441\u0447\u0451\u0442 \u0432 NX.");
                NXOpen.CAM.OrientGeometry group = NearestMcs(operation);
                if (group == null) throw new InvalidOperationException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D\u0430 \u0421\u041A\u0421 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438.");
                if (frameErrors.ContainsKey(group.Tag)) throw new InvalidOperationException(frameErrors[group.Tag]);
                double[] origin;
                if (!origins.TryGetValue(group.Tag, out origin))
                {
                    try { origin = ReadOrigin(part, group); origins.Add(group.Tag, origin); }
                    catch (Exception ex)
                    {
                        frameErrors[group.Tag] = "\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C \u0421\u041A\u0421: " + ex.Message;
                        throw new InvalidOperationException(frameErrors[group.Tag], ex);
                    }
                }
                double? minimum = ToolpathMinimum(operation, origin);
                if (!minimum.HasValue) throw new InvalidOperationException("\u0412 \u0442\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u0438 \u043D\u0435\u0442 \u0434\u043E\u0441\u0442\u0443\u043F\u043D\u044B\u0445 \u043F\u0435\u0440\u0435\u043C\u0435\u0449\u0435\u043D\u0438\u0439.");
                string newName = NameWithZmin(oldName, minimum.Value);
                if (newName == oldName) result.unchanged++;
                else result.planned.Add(new Rename { Operation = operation, Old = oldName, New = newName });
            }
            catch (Exception ex) { result.skipped.Add(oldName + " \u2014 " + ex.Message); }
        }
        result.RemoveConflicts();
        return result;
    }

    private static NXOpen.CAM.OrientGeometry NearestMcs(NXOpen.CAM.Operation operation)
    {
        HashSet<Tag> seen = new HashSet<Tag>(); seen.Add(operation.Tag);
        NCGroup group = operation.GetParent(CamSetup.View.Geometry);
        while (group != null)
        {
            if (!seen.Add(group.Tag)) throw new InvalidOperationException("\u041E\u0431\u043D\u0430\u0440\u0443\u0436\u0435\u043D \u0446\u0438\u043A\u043B \u0432 \u0434\u0435\u0440\u0435\u0432\u0435 \u0433\u0435\u043E\u043C\u0435\u0442\u0440\u0438\u0438 CAM.");
            NXOpen.CAM.OrientGeometry mcs = group as NXOpen.CAM.OrientGeometry;
            if (mcs != null) return mcs;
            group = group.GetParent();
        }
        return null;
    }

    private static double[] ReadOrigin(Part part, NXOpen.CAM.OrientGeometry group)
    {
        if (group.OwningPart == null || group.OwningPart.Tag != part.Tag)
            throw new InvalidOperationException("MCS \u043F\u0440\u0438\u043D\u0430\u0434\u043B\u0435\u0436\u0438\u0442 \u0434\u0440\u0443\u0433\u043E\u0439 \u0434\u0435\u0442\u0430\u043B\u0438. \u0421\u0434\u0435\u043B\u0430\u0439\u0442\u0435 CAM-\u0444\u0430\u0439\u043B \u0440\u0430\u0431\u043E\u0447\u0435\u0439 \u0438 \u043E\u0442\u043E\u0431\u0440\u0430\u0436\u0430\u0435\u043C\u043E\u0439 \u0434\u0435\u0442\u0430\u043B\u044C\u044E \u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A.");
        NXOpen.CAM.MillOrientGeomBuilder builder = part.CAMSetup.CAMGroupCollection.CreateMillOrientGeomBuilder(group);
        try
        {
            CartesianCoordinateSystem csys = builder.Mcs;
            if (csys == null) throw new InvalidOperationException("\u0423 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u043E\u0439 \u0433\u0440\u0443\u043F\u043F\u044B \u043D\u0435 \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0435\u043D\u0430 MCS.");
            Vector3d x, y; csys.GetDirections(out x, out y);
            double[] ux = ZminGeometry.Unit(Xyz(x)), uy = ZminGeometry.Unit(Xyz(y));
            if (Math.Abs(ZminGeometry.Dot(ux, uy)) > 1e-6)
                throw new InvalidOperationException("\u041E\u0441\u0438 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u043E\u0439 MCS \u043D\u0435 \u043F\u0435\u0440\u043F\u0435\u043D\u0434\u0438\u043A\u0443\u043B\u044F\u0440\u043D\u044B.");
            ZminGeometry.Unit(ZminGeometry.Cross(ux, uy));
            return Xyz(csys.Origin);
        }
        finally { builder.Destroy(); } // Read only; never Commit the MCS builder.
    }

    private static double[] Xyz(Point3d p) { return CheckedPoint(p.X, p.Y, p.Z); }
    private static double[] Xyz(Vector3d p) { return CheckedPoint(p.X, p.Y, p.Z); }
    private static double[] CheckedPoint(double x, double y, double z)
    { return new double[] { ZminGeometry.Finite(x), ZminGeometry.Finite(y), ZminGeometry.Finite(z) }; }

    internal static double? ToolpathMinimum(NXOpen.CAM.Operation operation, double[] origin)
    {
        NXOpen.CAM.Path path = operation.GetPath();
        if (path == null) return null;
        if (path.HasSubPath()) throw new InvalidOperationException("Zmin \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u0435\u043D \u0434\u043B\u044F \u0441\u043E\u0441\u0442\u0430\u0432\u043D\u043E\u0439 \u0442\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u0438 \u0441 \u043F\u043E\u0434\u0447\u0438\u043D\u0451\u043D\u043D\u044B\u043C\u0438 \u043F\u0443\u0442\u044F\u043C\u0438.");
        int count = path.NumberOfToolpathEvents;
        if (count <= 0) return null;
        string mode = path.ToolAxisType.ToString();
        if (mode != "Three" && mode != "Five")
            throw new InvalidOperationException("\u041D\u0435\u0438\u0437\u0432\u0435\u0441\u0442\u043D\u044B\u0439 \u0444\u043E\u0440\u043C\u0430\u0442 \u043E\u0441\u0438 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430: " + mode);
        foreach (double coordinate in origin) ZminGeometry.Finite(coordinate);
        double? minimum = null; double[] previous = null, previousAxis = null;
        List<ZminCycleDepth.Hole> cycleHoles = null;
        NXOpen.CAM.PathEvent current = null;
        try
        {
            current = path.GetFirstEvent();
            for (int i = 0; i < count; i++)
            {
                if (current == null) throw new InvalidOperationException("\u0422\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u044F \u0437\u0430\u043A\u043E\u043D\u0447\u0438\u043B\u0430\u0441\u044C \u0434\u043E \u043F\u043E\u0441\u043B\u0435\u0434\u043D\u0435\u0433\u043E \u0441\u043E\u0431\u044B\u0442\u0438\u044F.");
                NXOpen.CAM.CamPathMotionType type;
                NXOpen.CAM.CamPathMotionShapeType shape;
                if (path.IsToolpathEventAMotion(current, out type, out shape))
                {
                    NXOpen.CAM.PathLinearMotion motion = null;
                    try
                    {
                        if (shape == NXOpen.CAM.CamPathMotionShapeType.Linear) motion = path.GetLinearMotion(current);
                        else if (shape == NXOpen.CAM.CamPathMotionShapeType.Circular) motion = path.GetCircularMotion(current);
                        else if (shape == NXOpen.CAM.CamPathMotionShapeType.Helical) motion = path.GetHelixMotion(current);
                        else throw new InvalidOperationException("Zmin: \u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u0430\u044F \u0444\u043E\u0440\u043C\u0430 \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u044F " + shape);
                        double[] end = Xyz(motion.EndPoint);
                        double[] axis;
                        try { axis = ZminGeometry.Unit(Xyz(motion.ToolAxis)); }
                        catch (Exception ex) { throw new InvalidOperationException("\u041D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u043E \u043D\u0430\u043F\u0440\u0430\u0432\u043B\u0435\u043D\u0438\u0435 \u043E\u0441\u0438 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430 \u0432 \u0442\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u0438: " + ex.Message, ex); }
                        double value = ZminGeometry.Dot(ZminGeometry.Subtract(end, origin), axis);
                        if (type == NXOpen.CAM.CamPathMotionType.Cycle)
                        {
                            if (shape != NXOpen.CAM.CamPathMotionShapeType.Linear)
                                throw new InvalidOperationException("\u041d\u0435\u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043c\u0430\u044f \u0444\u043e\u0440\u043c\u0430 \u0434\u0432\u0438\u0436\u0435\u043d\u0438\u044f \u0446\u0438\u043a\u043b\u0430.");
                            if (cycleHoles == null) cycleHoles = ZminCycleDepth.Read(operation);
                            value = ZminCycleDepth.TipMinimum(cycleHoles, end, axis, origin);
                        }
                        else if (shape != NXOpen.CAM.CamPathMotionShapeType.Linear)
                        {
                            if (previousAxis != null)
                            {
                                double[] difference = ZminGeometry.Subtract(axis, previousAxis);
                                if (ZminGeometry.Dot(difference, difference) > 1e-16)
                                    throw new InvalidOperationException("\u0414\u0443\u0433\u0430 \u0438\u043B\u0438 \u0432\u0438\u043D\u0442\u043E\u0432\u043E\u0435 \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u0435 \u0441 \u0438\u0437\u043C\u0435\u043D\u0435\u043D\u0438\u0435\u043C \u043E\u0441\u0438 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430: \u043D\u0435\u0434\u043E\u0441\u0442\u0430\u0442\u043E\u0447\u043D\u043E \u0434\u0430\u043D\u043D\u044B\u0445 \u0434\u043B\u044F \u043F\u0435\u0440\u0435\u0441\u0447\u0451\u0442\u0430 Z \u043C\u0435\u0436\u0434\u0443 \u0442\u043E\u0447\u043A\u0430\u043C\u0438.");
                            }
                            NXOpen.CAM.PathCircularMotion arc = (NXOpen.CAM.PathCircularMotion)motion;
                            if (arc.Direction != NXOpen.CAM.CamPathDir.Clockwise && arc.Direction != NXOpen.CAM.CamPathDir.Counterclockwise)
                                throw new InvalidOperationException("\u041D\u0435 \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0435\u043D\u043E \u043D\u0430\u043F\u0440\u0430\u0432\u043B\u0435\u043D\u0438\u0435 \u0434\u0443\u0433\u0438 \u0442\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u0438.");
                            double? turns = shape == NXOpen.CAM.CamPathMotionShapeType.Helical ?
                                (double?)((NXOpen.CAM.PathHelixMotion)motion).NumberOfRevolutions : null;
                            value = ZminGeometry.ArcMinimum(previous, end, Xyz(arc.ArcCenter), Xyz(arc.ArcAxis),
                                arc.Direction == NXOpen.CAM.CamPathDir.Clockwise, axis, origin, turns);
                        }
                        minimum = minimum.HasValue ? Math.Min(minimum.Value, value) : value;
                        previous = end; previousAxis = axis;
                    }
                    finally { if (motion != null) motion.Dispose(); }
                }
                NXOpen.CAM.PathEvent next = i + 1 < count ? current.GetNext() : null;
                NXOpen.CAM.PathEvent finished = current; current = next;
                finished.Dispose();
            }
        }
        finally { if (current != null) current.Dispose(); }
        return minimum.HasValue ? (double?)ZminGeometry.Finite(minimum.Value) : null;
    }

    private void RemoveConflicts()
    {
        HashSet<Tag> moving = new HashSet<Tag>();
        foreach (Rename item in planned) moving.Add(item.Operation.Tag);
        List<string> occupied = new List<string>(), desired = new List<string>();
        foreach (CamObject obj in allObjects) if (!moving.Contains(obj.Tag)) occupied.Add(obj.Name);
        foreach (Rename item in planned) desired.Add(item.New);
        List<string> names = ZminNames.Unique(desired, occupied);
        for (int i = 0; i < planned.Count; i++) planned[i].New = names[i];
    }

    private static void SetName(NXOpen.CAM.Operation operation, string name)
    {
        operation.SetName(name);
        if (operation.Name != name)
            throw new InvalidOperationException("NX \u0438\u0437\u043C\u0435\u043D\u0438\u043B \u0437\u0430\u043F\u0440\u043E\u0448\u0435\u043D\u043D\u043E\u0435 \u0438\u043C\u044F \u00AB" + name + "\u00BB \u043D\u0430 \u00AB" + operation.Name + "\u00BB.");
    }

    internal void Apply(Session session)
    {
        if (planned.Count == 0) return;
        HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CamObject obj in allObjects) reserved.Add(obj.Name);
        foreach (Rename item in planned) reserved.Add(item.New);
        for (int i = 0; i < planned.Count; i++)
        {
            int number = i + 1;
            string temporary;
            do { temporary = "ZMIN_TMP_" + number.ToString(CultureInfo.InvariantCulture); number++; }
            while (!reserved.Add(temporary));
            planned[i].Temporary = temporary;
        }
        Session.UndoMarkId mark = session.SetUndoMark(Session.MarkVisibility.Invisible, ScriptInfo.WindowTitle("Zmin"));
        try
        {
            foreach (Rename item in planned) SetName(item.Operation, item.Temporary);
            foreach (Rename item in planned) SetName(item.Operation, item.New);
        }
        catch (Exception ex)
        {
            try
            {
                session.UndoToMark(mark, null);
                foreach (Rename item in planned)
                    if (item.Operation.Name != item.Old) throw new InvalidOperationException("\u041D\u0435 \u0432\u043E\u0441\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D\u043E \u0438\u043C\u044F: " + item.Old);
            }
            catch (Exception rollback)
            { throw new InvalidOperationException("\u041F\u0435\u0440\u0435\u0438\u043C\u0435\u043D\u043E\u0432\u0430\u043D\u0438\u0435 \u043F\u0440\u0435\u0440\u0432\u0430\u043D\u043E. \u0410\u0432\u0442\u043E\u043C\u0430\u0442\u0438\u0447\u0435\u0441\u043A\u0430\u044F \u043E\u0442\u043C\u0435\u043D\u0430 \u043D\u0435 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0430. \u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0438\u043C\u0435\u043D\u0430 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439 \u0438 \u0432\u044B\u043F\u043E\u043B\u043D\u0438\u0442\u0435 \u043E\u0442\u043C\u0435\u043D\u0443 \u0432 NX.", new AggregateException(ex, rollback)); }
            throw new InvalidOperationException("\u041F\u0435\u0440\u0435\u0438\u043C\u0435\u043D\u043E\u0432\u0430\u043D\u0438\u0435 \u043F\u0440\u0435\u0440\u0432\u0430\u043D\u043E. \u0418\u043C\u0435\u043D\u0430 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439 \u0432\u043E\u0441\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D\u044B.\n\n" + ex.Message, ex);
        }
        finally { try { session.DeleteUndoMark(mark, null); } catch { } }
        try { UFSession.GetUFSession().UiOnt.Refresh(); }
        catch (Exception ex) { refreshError = ex.Message; }
    }

    internal string Result()
    {
        StringBuilder text = new StringBuilder("Zmin: " + scope + ".\n\u041E\u0431\u0440\u0430\u0431\u043E\u0442\u0430\u043D\u043E: " + total
            + ".\n\u041F\u0435\u0440\u0435\u0438\u043C\u0435\u043D\u043E\u0432\u0430\u043D\u043E: " + planned.Count + ".\n\u0423\u0436\u0435 \u0430\u043A\u0442\u0443\u0430\u043B\u044C\u043D\u044B: " + unchanged + ".\n\u041F\u0440\u043E\u043F\u0443\u0449\u0435\u043D\u043E: " + skipped.Count + ".");
        if (planned.Count > 0) text.Append("\n\n\u041E\u0442\u043C\u0435\u043D\u0430 \u0438\u0437\u043C\u0435\u043D\u0435\u043D\u0438\u0439 \u0432 NX: Ctrl+Z.");
        if (refreshError != null) text.Append("\n\n\u0418\u043C\u0435\u043D\u0430 \u0438\u0437\u043C\u0435\u043D\u0435\u043D\u044B, \u043D\u043E \u043E\u0431\u043D\u043E\u0432\u0438\u0442\u044C \u043D\u0430\u0432\u0438\u0433\u0430\u0442\u043E\u0440 \u043D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C: " + refreshError);
        if (skipped.Count > 0)
        {
            text.Append("\n\n\u041F\u0440\u043E\u043F\u0443\u0449\u0435\u043D\u043D\u044B\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438:");
            for (int i = 0; i < Math.Min(8, skipped.Count); i++) text.Append("\n\u2022 " + skipped[i]);
            if (skipped.Count > 8) text.Append("\n\u0418 \u0435\u0449\u0451 " + (skipped.Count - 8) + " \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439.");
        }
        return text.ToString();
    }
}

// Same naming rules as the Python Zmin journal and setup-sheet preparation.
internal static class ZminNames
{
    private const string Copy = @"COPY(?:[0-9]+|_[0-9]+)?";
    private const string Number = @"[+-]?(?:[0-9]+(?:[.,][0-9]*)?|[.,][0-9]+)";
    private static readonly Regex Prefix = new Regex(@"^((?:[0-9]+_)*)(?:" + Copy + @"_)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Suffix = new Regex(@"(?:_(?:" + Copy + @"|Z" + Number + @"))+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string BaseName(string name)
    {
        string body = Suffix.Replace(Prefix.Replace(name, "$1"), "");
        if (body.Length == 0) throw new InvalidOperationException("\u041f\u043e\u0441\u043b\u0435 \u0443\u0434\u0430\u043b\u0435\u043d\u0438\u044f COPY \u0438 \u0441\u0442\u0430\u0440\u044b\u0445 \u0441\u0443\u0444\u0444\u0438\u043a\u0441\u043e\u0432 Z \u0438\u043c\u044f \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u0438 \u043f\u0443\u0441\u0442\u043e\u0435.");
        return body;
    }

    internal static List<string> Unique(List<string> names, IEnumerable<string> occupied)
    {
        // Natural targets take priority over counters generated for other operations.
        HashSet<string> reserved = new HashSet<string>(occupied, StringComparer.OrdinalIgnoreCase);
        List<string> result = new List<string>(names);
        List<int> collisions = new List<int>();
        for (int i = 0; i < result.Count; i++)
            if (!reserved.Add(result[i])) collisions.Add(i);
        foreach (int index in collisions)
        {
            int marker = result[index].LastIndexOf("_Z", StringComparison.Ordinal);
            if (marker <= 0) throw new InvalidOperationException("\u041d\u0435\u0434\u043e\u0441\u0442\u0443\u043f\u0435\u043d \u043a\u043e\u043d\u0435\u0447\u043d\u044b\u0439 \u0441\u0443\u0444\u0444\u0438\u043a\u0441 Z \u0434\u043b\u044f \u043d\u0443\u043c\u0435\u0440\u0430\u0446\u0438\u0438 \u0438\u043c\u0435\u043d\u0438.");
            string body = result[index].Substring(0, marker), depth = result[index].Substring(marker);
            int number = 1;
            string candidate;
            do { candidate = body + "_" + number.ToString(CultureInfo.InvariantCulture) + depth; number++; }
            while (!reserved.Add(candidate));
            result[index] = candidate;
        }
        return result;
    }
}

// Same supported cycle profiles and guards as NX_Operation_Zmin.
// Read-only builders are destroyed without committing or regenerating the path.
internal static class ZminCycleDepth
{
    internal sealed class Hole
    {
        internal double[] Point, Axis;
        internal double Depth;
        internal string FeatureType;
    }

    private static void CheckParameter(UFSession uf, int index, string expectedName)
    {
        UFParam.IndexAttribute attributes;
        uf.Param.AskParamAttributes(index, out attributes);
        if (!String.Equals((attributes.name ?? "").Trim(), expectedName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("\u041d\u0435 \u0441\u043e\u0432\u043f\u0430\u043b\u043e \u043e\u043f\u0438\u0441\u0430\u043d\u0438\u0435 \u043f\u0430\u0440\u0430\u043c\u0435\u0442\u0440\u0430 " + expectedName);
    }

    private static string ParameterText(UFSession uf, Tag tag, int index, string name)
    {
        CheckParameter(uf, index, name);
        string value; uf.Param.AskStrValue(tag, index, out value);
        return value;
    }

    private static double ParameterNumber(UFSession uf, Tag tag, int index, string name)
    {
        CheckParameter(uf, index, name);
        double value; uf.Param.AskDoubleValue(tag, index, out value);
        return ZminGeometry.Finite(value);
    }

    private static double FeatureNumber(NXOpen.CAM.FBM.Feature feature, string name)
    {
        // The operation-local feature is authoritative for DEPTH.
        return ZminGeometry.Finite(feature.GetAttribute(name).GetDoubleValue());
    }

    private static Hole FeatureLocation(NXOpen.CAM.FBM.Feature feature)
    {
        Hole result = new Hole();
        result.Point = new double[3]; result.Axis = new double[3];
        string[] coordinates = new string[] { "X", "Y", "Z" };
        for (int i = 0; i < 3; i++)
        {
            result.Point[i] = FeatureNumber(feature, coordinates[i] + "_POSITION");
            // NXHOLE D points into the hole; CL ToolAxis points out.
            result.Axis[i] = -FeatureNumber(feature, coordinates[i] + "_ORIENTATION_D");
        }
        result.Axis = ZminGeometry.Unit(result.Axis);
        return result;
    }

    internal static bool SameHole(double[] point, double[] axis, double[] otherPoint, double[] otherAxis)
    {
        double scale = 0;
        for (int i = 0; i < 3; i++) scale = Math.Max(scale, Math.Max(Math.Abs(point[i]), Math.Abs(otherPoint[i])));
        // Allow native FBM/CL coordinate rounding while requiring a unique match.
        double tolerance = Math.Max(1e-5, scale * 1e-10);
        double[] delta = ZminGeometry.Subtract(point, otherPoint), axisDelta = ZminGeometry.Subtract(axis, otherAxis);
        return ZminGeometry.Dot(delta, delta) <= tolerance * tolerance && ZminGeometry.Dot(axisDelta, axisDelta) <= 1e-12;
    }

    internal static bool SameHoleAxis(double[] point, double[] axis, double[] otherPoint, double[] otherAxis)
    {
        // Only classify the linked model feature: local and model entries may
        // lie on different axial surfaces. Cycle/local matching stays strict.
        double scale = 0;
        for (int i = 0; i < 3; i++) scale = Math.Max(scale, Math.Max(Math.Abs(point[i]), Math.Abs(otherPoint[i])));
        double tolerance = Math.Max(1e-5, scale * 1e-10);
        double[] delta = ZminGeometry.Subtract(point, otherPoint), axisDelta = ZminGeometry.Subtract(axis, otherAxis);
        double[] lateral = ZminGeometry.Cross(delta, axis), otherLateral = ZminGeometry.Cross(delta, otherAxis);
        return ZminGeometry.Dot(axisDelta, axisDelta) <= 1e-12 &&
            ZminGeometry.Dot(lateral, lateral) <= tolerance * tolerance &&
            ZminGeometry.Dot(otherLateral, otherLateral) <= tolerance * tolerance;
    }

    internal static List<Hole> Read(NXOpen.CAM.Operation operation)
    {
        if (!(operation is NXOpen.CAM.HoleDrilling))
            throw new InvalidOperationException("\u0413\u043b\u0443\u0431\u0438\u043d\u0430 \u044d\u0442\u043e\u0433\u043e \u0442\u0438\u043f\u0430 \u0446\u0438\u043a\u043b\u0430 \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f; Z0 \u043d\u0435 \u043f\u043e\u0434\u0441\u0442\u0430\u0432\u043b\u044f\u0435\u0442\u0441\u044f.");
        string status = operation.GetStatus().ToString();
        if (status != "Complete" && status != "Approved" && status != "Repost")
            throw new InvalidOperationException("\u0414\u043b\u044f \u0433\u043b\u0443\u0431\u0438\u043d\u044b \u0446\u0438\u043a\u043b\u0430 \u043d\u0443\u0436\u043d\u0430 \u0430\u043a\u0442\u0443\u0430\u043b\u044c\u043d\u0430\u044f \u0442\u0440\u0430\u0435\u043a\u0442\u043e\u0440\u0438\u044f; \u043f\u0435\u0440\u0435\u0441\u0447\u0438\u0442\u0430\u0439\u0442\u0435 \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u044e \u0432 NX.");
        UFSession uf = UFSession.GetUFSession();
        string subtype = ParameterText(uf, operation.Tag, 154, "System Template Subtype");
        string featureType = ParameterText(uf, operation.Tag, 8101, "Feature Type Name");
        bool spot = subtype == "SPOT_DRILLING" && featureType == "NXHOLECENTER";
        bool drill = subtype == "DRILLING" && featureType == "NXHOLE";
        if (!spot && !drill)
            throw new InvalidOperationException("\u041d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0430\u043d\u0430 \u0433\u043b\u0443\u0431\u0438\u043d\u0430 \u0446\u0438\u043a\u043b\u0430 " + subtype + " / " + featureType);
        Part part = operation.OwningPart as Part;
        if (part == null) throw new InvalidOperationException("\u041d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d\u0430 \u0434\u0435\u0442\u0430\u043b\u044c \u0446\u0438\u043a\u043b\u0430.");
        NXOpen.CAM.HoleDrillingBuilder builder = part.CAMSetup.CAMOperationCollection.CreateHoleDrillingBuilder(operation);
        try
        {
            var geometry = builder.GetFeatureGeometry();
            if (geometry.UseModelDepth || builder.PredefinedDepth.Status)
                throw new InvalidOperationException("\u0426\u0438\u043a\u043b \u0441 \u0433\u043b\u0443\u0431\u0438\u043d\u043e\u0439 \u043f\u043e \u043c\u043e\u0434\u0435\u043b\u0438 \u0438\u043b\u0438 Predefined Depth \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");
            string drivePoint = builder.GetToolDrivePoint();
            bool tipDrive = drivePoint == "SYS_CL_TIP" && !builder.IgnoreToolTip;
            bool shoulderDrive = drill && drivePoint == "SYS_CL_SHOULDER" && builder.IgnoreToolTip;
            if (!tipDrive && !shoulderDrive)
                throw new InvalidOperationException("\u0426\u0438\u043a\u043b \u0438\u0441\u043f\u043e\u043b\u044c\u0437\u0443\u0435\u0442 \u0434\u0440\u0443\u0433\u0443\u044e \u0442\u043e\u0447\u043a\u0443 \u0438\u043d\u0441\u0442\u0440\u0443\u043c\u0435\u043d\u0442\u0430; \u0433\u043b\u0443\u0431\u0438\u043d\u0430 \u0432\u0435\u0440\u0448\u0438\u043d\u044b \u043d\u0435 \u043e\u043f\u0440\u0435\u0434\u0435\u043b\u0435\u043d\u0430.");
            string controlOffset = builder.ControlPointOffset.ToString();
            if (controlOffset != "NotSet" && controlOffset != "None")
                throw new InvalidOperationException("\u0421\u043c\u0435\u0449\u0435\u043d\u0438\u0435 \u043a\u043e\u043d\u0442\u0440\u043e\u043b\u044c\u043d\u043e\u0439 \u0442\u043e\u0447\u043a\u0438 \u0446\u0438\u043a\u043b\u0430 \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");
            if (builder.HoleDepthType.ToString() != "Point")
                throw new InvalidOperationException("\u041d\u0435\u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043c\u044b\u0439 \u0441\u043f\u043e\u0441\u043e\u0431 \u0437\u0430\u0434\u0430\u043d\u0438\u044f \u0433\u043b\u0443\u0431\u0438\u043d\u044b \u0446\u0438\u043a\u043b\u0430.");
            var cycle = builder.CycleTable;
            if (cycle.MotionOutput.ToString() != "MachineCycle")
                throw new InvalidOperationException("\u0422\u0438\u043f \u0432\u044b\u0432\u043e\u0434\u0430 \u0446\u0438\u043a\u043b\u0430 \u043d\u0435 \u0441\u043e\u043e\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u0442\u043e\u0447\u043a\u0430\u043c Cycle.");
            string cycleType = cycle.CycleType;
            if ((spot ? cycleType != "Drill,Csink" && cycleType != "Drill" && cycleType != "Drill,Deep" : cycleType != "Drill,Deep" && cycleType != "Drill") ||
                cycle.CycleTrackingPoint != "None")
                throw new InvalidOperationException("\u041d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0430\u043d \u0446\u0438\u043a\u043b \u0438\u043b\u0438 \u0435\u0433\u043e \u0442\u043e\u0447\u043a\u0430 \u043e\u0442\u0441\u043b\u0435\u0436\u0438\u0432\u0430\u043d\u0438\u044f: " + cycleType);
            if (Math.Abs(ZminGeometry.Finite(cycle.CsinkDiameter)) > 1e-10)
                throw new InvalidOperationException("\u0426\u0438\u043a\u043b \u0441 \u043e\u0442\u0434\u0435\u043b\u044c\u043d\u044b\u043c \u0434\u0438\u0430\u043c\u0435\u0442\u0440\u043e\u043c \u0437\u0435\u043d\u043a\u043e\u0432\u043a\u0438 \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");
            var cut = builder.CutParameters;
            if (Math.Abs(ZminGeometry.Finite(cut.BottomStock.Value)) > 1e-10 ||
                Math.Abs(ZminGeometry.Finite(cut.PartStock.Value)) > 1e-10)
                throw new InvalidOperationException("\u0426\u0438\u043a\u043b \u0441 \u043f\u0440\u0438\u043f\u0443\u0441\u043a\u043e\u043c \u043d\u0430 \u0434\u043d\u043e \u0438\u043b\u0438 \u0434\u0435\u0442\u0430\u043b\u044c \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");
            if (cut.BottomOffset.OffsetType.ToString() != "Distance")
                throw new InvalidOperationException("\u0414\u043b\u044f \u0446\u0438\u043a\u043b\u0430 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0430\u043d\u043e \u0442\u043e\u043b\u044c\u043a\u043e \u0441\u043c\u0435\u0449\u0435\u043d\u0438\u0435 \u0434\u043d\u0430 \u0440\u0430\u0441\u0441\u0442\u043e\u044f\u043d\u0438\u0435\u043c.");
            double bottomOffset = ZminGeometry.Finite(cut.BottomOffset.Distance);
            if (bottomOffset < 0 || (spot && Math.Abs(bottomOffset) > 1e-10))
                throw new InvalidOperationException("\u0422\u0430\u043a\u043e\u0435 \u0441\u043c\u0435\u0449\u0435\u043d\u0438\u0435 \u0434\u043d\u0430 \u0446\u0438\u043a\u043b\u0430 \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");

            NCGroup tool = operation.GetParent(NXOpen.CAM.CAMSetup.View.MachineTool);
            if (tool == null) throw new InvalidOperationException("\u041d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d \u0438\u043d\u0441\u0442\u0440\u0443\u043c\u0435\u043d\u0442 \u0446\u0438\u043a\u043b\u0430.");
            double diameter = ParameterNumber(uf, tool.Tag, 1000, "Tool Diameter");
            double angle = ParameterNumber(uf, tool.Tag, 1016, "Tool Point Angle"); // UF radians; FBM degrees.
            double tipLength = ParameterNumber(uf, tool.Tag, 1053, "Tool Point Length");
            if (diameter <= 0 || angle <= 0 || angle >= Math.PI || tipLength < 0)
                throw new InvalidOperationException("\u041d\u0435\u043a\u043e\u0440\u0440\u0435\u043a\u0442\u043d\u044b\u0435 \u0440\u0430\u0437\u043c\u0435\u0440\u044b \u0432\u0435\u0440\u0448\u0438\u043d\u044b \u0441\u0432\u0435\u0440\u043b\u0430.");
            int[] tipIndices = new int[] { 1176, 1177, 1181, 1182 };
            string[] tipNames = new string[] { "Tool Tip Diameter", "Tool Tip Length", "Tool Pilot Diameter", "Tool Pilot Length" };
            for (int i = 0; i < tipIndices.Length; i++)
                if (Math.Abs(ParameterNumber(uf, tool.Tag, tipIndices[i], tipNames[i])) > 1e-10)
                    throw new InvalidOperationException("\u0421\u043e\u0441\u0442\u0430\u0432\u043d\u0430\u044f \u0438\u043b\u0438 \u043f\u0438\u043b\u043e\u0442\u043d\u0430\u044f \u0432\u0435\u0440\u0448\u0438\u043d\u0430 \u0438\u043d\u0441\u0442\u0440\u0443\u043c\u0435\u043d\u0442\u0430 \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");
            if (Math.Abs(tipLength - diameter / (2 * Math.Tan(angle / 2))) > Math.Max(1e-6, diameter * 1e-6))
                throw new InvalidOperationException("\u0414\u043b\u0438\u043d\u0430 \u0432\u0435\u0440\u0448\u0438\u043d\u044b \u043d\u0435 \u0441\u043e\u043e\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u0441\u0442\u0430\u043d\u0434\u0430\u0440\u0442\u043d\u043e\u043c\u0443 \u043a\u043e\u043d\u0438\u0447\u0435\u0441\u043a\u043e\u043c\u0443 \u0441\u0432\u0435\u0440\u043b\u0443.");

            List<Hole> masters = new List<Hole>();
            if (drill)
            {
                // Master links classify through/blind only; their DEPTH is never used.
                foreach (NXOpen.CAM.CAMFeature master in part.CAMFeatures)
                {
                    bool linked = false;
                    foreach (NXOpen.CAM.Operation linkedOperation in master.GetOperations())
                        if (linkedOperation.Tag == operation.Tag) { linked = true; break; }
                    if (!linked) continue;
                    Hole location = FeatureLocation(master); location.FeatureType = master.Type;
                    masters.Add(location);
                }
            }
            int count = geometry.GeometryList.Length;
            if (count <= 0) throw new InvalidOperationException("\u041d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d\u044b \u043b\u043e\u043a\u0430\u043b\u044c\u043d\u044b\u0435 FBM-\u0434\u0430\u043d\u043d\u044b\u0435 \u0433\u043b\u0443\u0431\u0438\u043d\u044b \u0446\u0438\u043a\u043b\u0430.");
            List<Hole> holes = new List<Hole>();
            for (int i = 0; i < count; i++)
            {
                var featureSet = geometry.GetFeatureSet(i);
                if (featureSet.CustomPartOffset || featureSet.CustomStock)
                    throw new InvalidOperationException("\u0418\u043d\u0434\u0438\u0432\u0438\u0434\u0443\u0430\u043b\u044c\u043d\u043e\u0435 \u0441\u043c\u0435\u0449\u0435\u043d\u0438\u0435 \u0438\u043b\u0438 \u043f\u0440\u0438\u043f\u0443\u0441\u043a \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u044f \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");
                NXOpen.CAM.FBM.Feature feature = featureSet.GetFeature();
                Hole hole = FeatureLocation(feature);
                double depth = FeatureNumber(feature, "DEPTH");
                if (depth <= 0) throw new InvalidOperationException("\u0413\u043b\u0443\u0431\u0438\u043d\u0430 \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u044f \u043d\u0435 \u0437\u0430\u0434\u0430\u043d\u0430 \u043f\u043e\u043b\u043e\u0436\u0438\u0442\u0435\u043b\u044c\u043d\u044b\u043c \u0447\u0438\u0441\u043b\u043e\u043c.");
                if (Math.Abs(FeatureNumber(feature, "TIP_ANGLE") - angle * 180.0 / Math.PI) > 1e-5)
                    throw new InvalidOperationException("\u0423\u0433\u043e\u043b \u0432\u0435\u0440\u0448\u0438\u043d\u044b \u043b\u043e\u043a\u0430\u043b\u044c\u043d\u043e\u0433\u043e \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u044f \u043d\u0435 \u0441\u043e\u0432\u043f\u0430\u0434\u0430\u0435\u0442 \u0441 \u0438\u043d\u0441\u0442\u0440\u0443\u043c\u0435\u043d\u0442\u043e\u043c.");
                if (drill)
                {
                    // Count all linked types; even a coaxial blind feature makes
                    // the classification ambiguous. Never use the model's depth.
                    List<Hole> matches = masters.FindAll(delegate(Hole candidate) { return SameHoleAxis(hole.Point, hole.Axis, candidate.Point, candidate.Axis); });
                    if (matches.Count != 1)
                        throw new InvalidOperationException("\u041d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d\u043e \u0435\u0434\u0438\u043d\u0441\u0442\u0432\u0435\u043d\u043d\u043e\u0435 \u0441\u0432\u044f\u0437\u0430\u043d\u043d\u043e\u0435 \u0441\u043a\u0432\u043e\u0437\u043d\u043e\u0435 \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u0435 STEP1HOLE/STEP2HOLE \u043d\u0430 \u043e\u0441\u0438 \u043e\u0431\u0440\u0430\u0431\u043e\u0442\u043a\u0438 (\u0441\u043e\u0432\u043f\u0430\u0434\u0435\u043d\u0438\u0439: " + matches.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").");
                    if (matches[0].FeatureType != "STEP1HOLE" && matches[0].FeatureType != "STEP2HOLE")
                        throw new InvalidOperationException("\u041d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u043e \u0441\u043a\u0432\u043e\u0437\u043d\u043e\u0435 \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u0435 STEP1HOLE/STEP2HOLE: \u0442\u0438\u043f " + matches[0].FeatureType + " \u043f\u043e\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044f.");
                    if (feature.IsAttributeOverridden("SUBTYPE") || feature.GetAttribute("SUBTYPE").GetIntegerValue() != 0)
                        throw new InvalidOperationException("\u0418\u0437\u043c\u0435\u043d\u0451\u043d \u0442\u0438\u043f \u043b\u043e\u043a\u0430\u043b\u044c\u043d\u043e\u0433\u043e \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u044f; \u0441\u043a\u0432\u043e\u0437\u043d\u0430\u044f \u0433\u043b\u0443\u0431\u0438\u043d\u0430 \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u0430.");
                    if (Math.Abs(FeatureNumber(feature, "DIAMETER_1") - diameter) > Math.Max(1e-6, diameter * 1e-6))
                        throw new InvalidOperationException("\u0414\u0438\u0430\u043c\u0435\u0442\u0440 \u0441\u0432\u0435\u0440\u043b\u0430 \u043d\u0435 \u0441\u043e\u0432\u043f\u0430\u0434\u0430\u0435\u0442 \u0441 \u043b\u043e\u043a\u0430\u043b\u044c\u043d\u044b\u043c \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u0435\u043c.");
                    // Both verified drive-point modes report the physical tool tip.
                    depth += bottomOffset + tipLength;
                }
                hole.Depth = ZminGeometry.Finite(depth); holes.Add(hole);
            }
            return holes;
        }
        finally { builder.Destroy(); }
    }

    internal static double TipMinimum(List<Hole> holes, double[] point, double[] axis, double[] origin)
    {
        List<Hole> matches = holes.FindAll(delegate(Hole hole) { return SameHole(point, axis, hole.Point, hole.Axis); });
        if (matches.Count != 1)
            throw new InvalidOperationException("\u0422\u043e\u0447\u043a\u0443 Cycle \u043d\u0435 \u0443\u0434\u0430\u043b\u043e\u0441\u044c \u043e\u0434\u043d\u043e\u0437\u043d\u0430\u0447\u043d\u043e \u0441\u043e\u043f\u043e\u0441\u0442\u0430\u0432\u0438\u0442\u044c \u0441 \u0432\u0445\u043e\u0434\u043e\u043c \u0438 \u043e\u0441\u044c\u044e \u043e\u0442\u0432\u0435\u0440\u0441\u0442\u0438\u044f.");
        // P_tip = P_entry - depth * ToolAxis. Preserve the existing rotary projection.
        return ZminGeometry.Finite(ZminGeometry.Dot(ZminGeometry.Subtract(point, origin), axis) - matches[0].Depth);
    }
}

internal static class ZminGeometry
{
    internal static double Finite(double value)
    {
        if (Double.IsNaN(value) || Double.IsInfinity(value)) throw new InvalidOperationException("NX \u0432\u0435\u0440\u043D\u0443\u043B \u043D\u0435\u0447\u0438\u0441\u043B\u043E\u0432\u043E\u0435 \u0437\u043D\u0430\u0447\u0435\u043D\u0438\u0435.");
        return value;
    }
    internal static double Dot(double[] a, double[] b) { return a[0]*b[0] + a[1]*b[1] + a[2]*b[2]; }
    internal static double[] Subtract(double[] a, double[] b) { return new double[] { a[0]-b[0], a[1]-b[1], a[2]-b[2] }; }
    internal static double[] Scale(double[] a, double f) { return new double[] { a[0]*f, a[1]*f, a[2]*f }; }
    internal static double[] Cross(double[] a, double[] b)
    { return new double[] { a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0] }; }
    internal static double[] Unit(double[] v)
    {
        foreach (double coordinate in v) Finite(coordinate);
        double length = Math.Sqrt(Dot(v, v));
        if (length < 1e-10) throw new InvalidOperationException("\u041D\u0443\u043B\u0435\u0432\u043E\u0439 \u0432\u0435\u043A\u0442\u043E\u0440 \u0441\u0438\u0441\u0442\u0435\u043C\u044B \u043A\u043E\u043E\u0440\u0434\u0438\u043D\u0430\u0442.");
        return Scale(v, 1.0/length);
    }
    internal static double ArcMinimum(double[] start, double[] end, double[] center, double[] axis,
        bool clockwise, double[] zAxis, double[] origin, double? revolutions)
    {
        if (start == null) throw new InvalidOperationException("\u0423 \u0434\u0443\u0433\u043E\u0432\u043E\u0433\u043E \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u044F \u043D\u0435\u0442 \u043D\u0430\u0447\u0430\u043B\u044C\u043D\u043E\u0439 \u0442\u043E\u0447\u043A\u0438.");
        axis = Unit(axis);
        double[] delta0 = Subtract(start, center), delta1 = Subtract(end, center);
        double h0 = Dot(delta0, axis), h1 = Dot(delta1, axis);
        double[] radial = Subtract(delta0, Scale(axis, h0)), lastRadial = Subtract(delta1, Scale(axis, h1));
        double radius = Math.Sqrt(Dot(radial, radial)), tolerance = Math.Max(1e-7, radius*1e-6);
        if (radius <= 1e-10 || Math.Abs(Math.Sqrt(Dot(lastRadial, lastRadial))-radius) > tolerance)
            throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0432\u0435\u0440\u0438\u0442\u044C \u0440\u0430\u0434\u0438\u0443\u0441 \u0434\u0443\u0433\u0438 \u0442\u0440\u0430\u0435\u043A\u0442\u043E\u0440\u0438\u0438.");
        double[] tangent = Scale(Cross(axis, radial), clockwise ? -1.0 : 1.0);
        double period = 2*Math.PI, phase = Math.Atan2(Dot(lastRadial, tangent), Dot(lastRadial, radial));
        if (phase < 0) phase += period;
        double rise = h1-h0, sweep;
        if (!revolutions.HasValue)
        {
            if (Math.Abs(rise) > tolerance) throw new InvalidOperationException("\u041A\u043E\u043D\u0446\u044B \u043A\u0440\u0443\u0433\u043E\u0432\u043E\u0439 \u0434\u0443\u0433\u0438 \u043B\u0435\u0436\u0430\u0442 \u0432 \u0440\u0430\u0437\u043D\u044B\u0445 \u043F\u043B\u043E\u0441\u043A\u043E\u0441\u0442\u044F\u0445.");
            sweep = phase > 1e-10 ? phase : period; rise = 0;
        }
        else
        {
            sweep = Math.Abs(Finite(revolutions.Value))*period;
            if (sweep <= 1e-10) throw new InvalidOperationException("\u041D\u0435 \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0435\u043D\u043E \u0447\u0438\u0441\u043B\u043E \u0432\u0438\u0442\u043A\u043E\u0432 \u0432\u0438\u043D\u0442\u043E\u0432\u043E\u0433\u043E \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u044F.");
            if (Math.Abs(Math.IEEERemainder(sweep-phase, period))*radius > tolerance)
                throw new InvalidOperationException("\u0427\u0438\u0441\u043B\u043E \u0432\u0438\u0442\u043A\u043E\u0432 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043A\u043E\u043D\u0446\u0430\u043C \u0432\u0438\u043D\u0442\u043E\u0432\u043E\u0433\u043E \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u044F.");
        }
        double z0 = Dot(Subtract(start, origin), zAxis), z1 = Dot(Subtract(end, origin), zAxis);
        double a = Dot(radial, zAxis), b = Dot(tangent, zAxis), drift = Dot(axis, zAxis)*rise/sweep;
        double baseline = z0-a, minimum = Math.Min(z0, z1), amplitude = Math.Sqrt(a*a+b*b);
        if (amplitude > 1e-12 && Math.Abs(drift) <= amplitude)
        {
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, -drift/amplitude))), offset = Math.Atan2(a, b);
            foreach (double stationary in new double[] { angle-offset, -angle-offset })
            {
                double first = Math.Ceiling(-stationary/period), last = Math.Floor((sweep-stationary)/period);
                if (first > last) continue;
                foreach (double cycle in new double[] { first, last })
                {
                    double theta = stationary+cycle*period;
                    double value = baseline+a*Math.Cos(stationary)+b*Math.Sin(stationary)+drift*theta;
                    minimum = Math.Min(minimum, value);
                }
            }
        }
        return Finite(minimum);
    }
}

internal static class ToolDescriptionUpdate
{
    private const string PREFIX = "\u2300";
    private const string NUMBER_FORMAT = "0.######";
    private static string WINDOW_TITLE { get { return ScriptInfo.WindowTitle("Description \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432"); } }
    private const int TOOL_DIAMETER = 1000;      // UF_PARAM_TL_DIAMETER
    private const int TOOL_NUMBER = 1038;        // UF_PARAM_TL_NUMBER (T)
    private const int ADJUST_REGISTER = 1040;    // UF_PARAM_TL_ADJ_REG (H)
    private const int CUTCOM_REGISTER = 1041;    // UF_PARAM_TL_CUTCOM_REG (D)
    private const int CUTTER_DESCRIPTION = 1068; // UF_PARAM_TL_DESCRIPTION
    private const int INVALID_PARAM_INDEX = 1345036; // UF_CAM_ERROR_INVALID_INDEX

    private static Session session;
    private static UFSession uf;
    private static CamSetup setup;

    internal static string Run(Session currentSession, Part part, bool includeToolNumbers)
    {
        try { return ApplyAll(currentSession, part, includeToolNumbers); }
        finally { setup=null;uf=null;session=null; }
    }
    private static string ApplyAll(Session currentSession, Part part, bool includeToolNumbers)
    {
        session = currentSession; uf = UFSession.GetUFSession(); setup = part.CAMSetup;
        bool fatal = false;
        int changed = 0;
        int failed = 0;
        string firstError = null;
        string errorMessage = null;
        Session.UndoMarkId? batchMark = null;

        try
        {
            // Snapshot the collection before changing descriptions.
            List<NXOpen.CAM.Tool> tools = new List<NXOpen.CAM.Tool>();
            foreach (NCGroup group in setup.CAMGroupCollection)
            {
                NXOpen.CAM.Tool tool = group as NXOpen.CAM.Tool;
                if (tool != null && tool.OwningPart != null && tool.OwningPart.Tag == part.Tag)
                    tools.Add(tool);
            }

            batchMark = session.SetUndoMark(Session.MarkVisibility.Invisible,
                WINDOW_TITLE + ": \u043E\u0431\u043D\u043E\u0432\u0438\u0442\u044C \u043E\u043F\u0438\u0441\u0430\u043D\u0438\u044F \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432");

            foreach (NXOpen.CAM.Tool tool in tools)
            {
                string name = tool.Name;
                Session.UndoMarkId itemMark = session.SetUndoMark(Session.MarkVisibility.Invisible,
                    WINDOW_TITLE);
                try
                {
                    if (Apply(tool, includeToolNumbers)) changed++;
                }
                catch (Exception ex)
                {
                    // Undo any partially changed description on this tool.
                    try { session.UndoToMark(itemMark, null); }
                    catch (Exception undoEx)
                    {
                        throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043E\u0442\u043C\u0435\u043D\u0438\u0442\u044C \u0438\u0437\u043C\u0435\u043D\u0435\u043D\u0438\u0435 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430 "
                            + name + ": " + undoEx.Message + ". \u0418\u0441\u0445\u043E\u0434\u043D\u0430\u044F \u043E\u0448\u0438\u0431\u043A\u0430: " + ex.Message, undoEx);
                    }
                    failed++;
                    if (firstError == null) firstError = name + ": " + ex.Message;
                }
                finally
                {
                    try { session.DeleteUndoMark(itemMark, null); }
                    catch { /* A rollback may already have removed this mark. */ }
                }
            }

            if (changed > 0)
            {
                int errors = session.UpdateManager.DoUpdate(batchMark.Value);
                if (errors != 0)
                    throw new InvalidOperationException("NX \u0441\u043E\u043E\u0431\u0449\u0438\u043B \u043E\u0431 \u043E\u0448\u0438\u0431\u043A\u0430\u0445 \u043E\u0431\u043D\u043E\u0432\u043B\u0435\u043D\u0438\u044F: " + errors);
            }
            else
            {
                session.DeleteUndoMark(batchMark.Value, null);
                batchMark = null;
            }
        }
        catch (Exception ex)
        {
            fatal = true;
            errorMessage = "\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0437\u0430\u0432\u0435\u0440\u0448\u0438\u0442\u044C \u043E\u0431\u043D\u043E\u0432\u043B\u0435\u043D\u0438\u0435 \u043E\u043F\u0438\u0441\u0430\u043D\u0438\u0439.\n\n" + ex.Message;
            if (batchMark.HasValue)
            {
                try
                {
                    session.UndoToMark(batchMark.Value, null);
                    session.DeleteUndoMark(batchMark.Value, null);
                    errorMessage += "\n\n\u0418\u0437\u043C\u0435\u043D\u0435\u043D\u0438\u044F \u044D\u0442\u043E\u0433\u043E \u0437\u0430\u043F\u0443\u0441\u043A\u0430 \u043E\u0442\u043C\u0435\u043D\u0435\u043D\u044B.";
                }
                catch (Exception undoEx)
                {
                    errorMessage += "\n\n\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u043E\u043B\u043D\u043E\u0441\u0442\u044C\u044E \u043E\u0442\u043C\u0435\u043D\u0438\u0442\u044C \u0437\u0430\u043F\u0443\u0441\u043A: " + undoEx.Message;
                }
            }
        }

        if (errorMessage == null && failed > 0)
        {
            errorMessage = "\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0438\u0437\u043C\u0435\u043D\u0438\u0442\u044C \u043E\u043F\u0438\u0441\u0430\u043D\u0438\u0435 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432: " + failed
                + ". \u0418\u0437\u043C\u0435\u043D\u0435\u043D\u0438\u044F \u044D\u0442\u0438\u0445 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u0432 \u043E\u0442\u043C\u0435\u043D\u0435\u043D\u044B.\n\n\u041F\u0435\u0440\u0432\u0430\u044F \u043E\u0448\u0438\u0431\u043A\u0430:\n" + firstError;
        }

        try { uf.UiOnt.Refresh(); }
        catch (Exception ex)
        {
            if (errorMessage != null) errorMessage += "\n\n";
            errorMessage += "\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043E\u0431\u043D\u043E\u0432\u0438\u0442\u044C Operation Navigator: " + ex.Message;
        }

        if (fatal) throw new InvalidOperationException(errorMessage);
        return errorMessage;
    }

    private static bool Apply(NXOpen.CAM.Tool tool, bool includeToolNumbers)
    {
        NXOpen.CAM.Tool.Types type;
        NXOpen.CAM.Tool.Subtypes subtype;
        tool.GetTypeAndSubtype(out type, out subtype);
        // These families expose a nominal cutting diameter through this parameter.
        if (type != NXOpen.CAM.Tool.Types.Mill && type != NXOpen.CAM.Tool.Types.Drill && type != NXOpen.CAM.Tool.Types.Barrel
            && type != NXOpen.CAM.Tool.Types.Tcutter && type != NXOpen.CAM.Tool.Types.MillForm)
            return false;

        double diameter;
        uf.Param.AskDoubleValue(tool.Tag, TOOL_DIAMETER, out diameter);
        if (Double.IsNaN(diameter) || Double.IsInfinity(diameter) || diameter <= 0.0
            || Math.Round(diameter, 6, MidpointRounding.AwayFromZero) <= 0.0)
            return false;

        int toolNumber = 0;
        int adjustRegister = 0;
        int? cutcomRegister = null;
        string value = PREFIX + diameter.ToString(NUMBER_FORMAT, CultureInfo.InvariantCulture);
        if (includeToolNumbers)
        {
            // T and H are required; D is optional only when NX reports it as absent.
            // A readable zero remains D0. Other read errors must not be hidden.
            toolNumber = ReadToolInteger(tool, TOOL_NUMBER, "Tool Number");
            adjustRegister = ReadToolInteger(tool, ADJUST_REGISTER, "Adjust Register");
            cutcomRegister = ReadOptionalCutcomRegister(tool);
            value += "_T" + toolNumber.ToString(CultureInfo.InvariantCulture)
                + "_H" + adjustRegister.ToString(CultureInfo.InvariantCulture);
            if (cutcomRegister.HasValue)
                value += "_D" + cutcomRegister.Value.ToString(CultureInfo.InvariantCulture);
        }
        if (ReadGeneralDescription(tool) == value && ReadCutterDescription(tool) == value)
            return false;

        WriteDescriptions(tool, value);
        if (ReadGeneralDescription(tool) != value || ReadCutterDescription(tool) != value)
            throw new InvalidOperationException("NX \u043D\u0435 \u043F\u043E\u0434\u0442\u0432\u0435\u0440\u0434\u0438\u043B \u0437\u0430\u043F\u0438\u0441\u0430\u043D\u043D\u044B\u0439 \u0442\u0435\u043A\u0441\u0442 \u043E\u043F\u0438\u0441\u0430\u043D\u0438\u044F.");

        double afterDiameter;
        uf.Param.AskDoubleValue(tool.Tag, TOOL_DIAMETER, out afterDiameter);
        if (Double.IsNaN(afterDiameter) || Double.IsInfinity(afterDiameter)
            || Math.Abs(afterDiameter - diameter) > Math.Max(1e-9, Math.Abs(diameter) * 1e-12))
            throw new InvalidOperationException("\u041A\u043E\u043D\u0442\u0440\u043E\u043B\u044C \u0434\u0438\u0430\u043C\u0435\u0442\u0440\u0430 \u043F\u043E\u0441\u043B\u0435 \u0437\u0430\u043F\u0438\u0441\u0438 \u043D\u0435 \u043F\u0440\u043E\u0439\u0434\u0435\u043D.");

        if (includeToolNumbers && (ReadToolInteger(tool, TOOL_NUMBER, "Tool Number") != toolNumber
            || ReadToolInteger(tool, ADJUST_REGISTER, "Adjust Register") != adjustRegister
            || ReadOptionalCutcomRegister(tool) != cutcomRegister))
            throw new InvalidOperationException("\u041A\u043E\u043D\u0442\u0440\u043E\u043B\u044C \u043D\u043E\u043C\u0435\u0440\u043E\u0432 T/H/D \u043F\u043E\u0441\u043B\u0435 \u0437\u0430\u043F\u0438\u0441\u0438 \u043D\u0435 \u043F\u0440\u043E\u0439\u0434\u0435\u043D.");

        return true;
    }

    private static int ReadToolInteger(NXOpen.CAM.Tool tool, int parameterIndex, string fieldName)
    {
        try
        {
            int value;
            uf.Param.AskIntValue(tool.Tag, parameterIndex, out value);
            return value;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C " + fieldName
                + " \u0432 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0430\u0445 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430: " + ex.Message, ex);
        }
    }

    private static int? ReadOptionalCutcomRegister(NXOpen.CAM.Tool tool)
    {
        try
        {
            UFParam.Status status;
            uf.Param.AskParamStatus(tool.Tag, CUTCOM_REGISTER, out status);
            if (status == UFParam.Status.InvalidIndex)
                return null;

            int value;
            uf.Param.AskIntValue(tool.Tag, CUTCOM_REGISTER, out value);
            return value;
        }
        catch (NXException ex)
        {
            // An explicit invalid-index error also identifies an absent parameter.
            if (ex.ErrorCode == INVALID_PARAM_INDEX)
                return null;

            throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C Cutcom Register"
                + " \u0432 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0430\u0445 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430: " + ex.Message, ex);
        }
    }

    private static string ReadGeneralDescription(NXOpen.CAM.Tool tool)
    {
        NXOpen.CAM.NCGroupBuilder builder = setup.CAMGroupCollection.CreateNcgroupBuilder(tool);
        try { return builder.Description ?? ""; }
        finally { builder.Destroy(); }
    }

    private static string ReadCutterDescription(NXOpen.CAM.Tool tool)
    {
        string value;
        uf.Param.AskStrValue(tool.Tag, CUTTER_DESCRIPTION, out value);
        return value ?? "";
    }

    private static void WriteDescriptions(NXOpen.CAM.Tool tool, string value)
    {
        // General Description and Cutter Description can be distinct fields.
        if (ReadGeneralDescription(tool) != value)
        {
            NXOpen.CAM.NCGroupBuilder builder = setup.CAMGroupCollection.CreateNcgroupBuilder(tool);
            try
            {
                builder.Description = value;
                builder.Commit();
            }
            finally { builder.Destroy(); }
        }
        if (ReadCutterDescription(tool) != value)
            uf.Param.SetStrValue(tool.Tag, CUTTER_DESCRIPTION, value);
    }

}
internal static class ProgramSelection
{
    public static List<ProgramJob> Build(NCGroup root, Tag[] tags)
    {
        if (root == null) throw new InvalidOperationException("\u041D\u0435\u0442 \u0434\u0435\u0440\u0435\u0432\u0430 \u00AB\u041F\u043E\u0440\u044F\u0434\u043E\u043A \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u00BB.");
        if (tags == null || tags.Length == 0) throw new InvalidOperationException("\u041D\u0435 \u0432\u044B\u0431\u0440\u0430\u043D\u044B \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u044B \u0438\u043B\u0438 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438.");
        HashSet<Tag> selected = new HashSet<Tag>(tags), found = new HashSet<Tag>();
        if (selected.Contains(root.Tag)) throw new InvalidOperationException("\u041A\u043E\u0440\u0435\u043D\u044C \u0434\u0435\u0440\u0435\u0432\u0430 \u0432\u044B\u0431\u0438\u0440\u0430\u0442\u044C \u043D\u0435\u043B\u044C\u0437\u044F. \u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u043D\u044B\u0435 \u043F\u0430\u043F\u043A\u0438 \u0438\u043B\u0438 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438 \u0432\u043D\u0443\u0442\u0440\u0438 \u043D\u0438\u0445.");
        List<ProgramJob> jobs = new List<ProgramJob>();
        Walk(root, root, "", selected, found, false, jobs);
        if (found.Count != selected.Count)
            throw new InvalidOperationException("\u0427\u0430\u0441\u0442\u044C \u0432\u044B\u0431\u043E\u0440\u0430 \u043D\u0435 \u043E\u0442\u043D\u043E\u0441\u0438\u0442\u0441\u044F \u043A \u0434\u0435\u0440\u0435\u0432\u0443 \u00AB\u041F\u043E\u0440\u044F\u0434\u043E\u043A \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u00BB. \u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u0442\u043E\u043B\u044C\u043A\u043E \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u043D\u044B\u0435 \u043F\u0430\u043F\u043A\u0438 \u0438\u043B\u0438 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438.");
        if (jobs.Count == 0) throw new InvalidOperationException("\u0412 \u0432\u044B\u0431\u043E\u0440\u0435 \u043D\u0435\u0442 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439 \u0434\u043B\u044F \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u0438\u0440\u043E\u0432\u0430\u043D\u0438\u044F.");
        return jobs;
    }

    private static bool Walk(NCGroup group, NCGroup root, string path, HashSet<Tag> selected,
        HashSet<Tag> found, bool selectedAncestor, List<ProgramJob> jobs)
    {
        bool whole = selected.Contains(group.Tag);
        if (whole)
        {
            if (selectedAncestor) Overlap();
            found.Add(group.Tag);
        }
        CamObject[] members = group.GetMembers();
        ProgramJob job = new ProgramJob(); job.Group = group; job.GroupPath = path; job.WholeGroup = whole;
        if (whole) job.Objects.Add(group);
        // Gather this folder before recursing: result rows follow folder preorder.
        foreach (CamObject member in members)
        {
            if (!(member is NXOpen.CAM.Operation) || !selected.Contains(member.Tag)) continue;
            if (selectedAncestor || whole) Overlap();
            if (group.Tag == root.Tag)
                throw new InvalidOperationException("\u041E\u043F\u0435\u0440\u0430\u0446\u0438\u044F \u00AB" + member.Name + "\u00BB \u043D\u0430\u0445\u043E\u0434\u0438\u0442\u0441\u044F \u0432 \u043A\u043E\u0440\u043D\u0435. \u041F\u0435\u0440\u0435\u043D\u0435\u0441\u0438\u0442\u0435 \u0435\u0451 \u0432 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u043D\u0443\u044E \u043F\u0430\u043F\u043A\u0443, \u0447\u0442\u043E\u0431\u044B \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0438\u0442\u044C \u0438\u043C\u044F \u0423\u041F.");
            found.Add(member.Tag); job.Objects.Add(member);
        }
        if (job.Objects.Count > 0) jobs.Add(job);
        bool hasOperation = false;
        foreach (CamObject member in members)
        {
            if (member is NXOpen.CAM.Operation) hasOperation = true;
            NCGroup child = member as NCGroup;
            if (child != null)
            {
                string childPath = path.Length == 0 ? child.Name : path + " / " + child.Name;
                if (Walk(child, root, childPath, selected, found, selectedAncestor || whole, jobs)) hasOperation = true;
            }
        }
        if (whole && !hasOperation) throw new InvalidOperationException("\u041D\u0435\u0442 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439 \u0432 \u043F\u0430\u043F\u043A\u0435 \u00AB" + path + "\u00BB.");
        return hasOperation;
    }
    private static void Overlap()
    {
        throw new InvalidOperationException("\u041E\u0434\u043D\u043E\u0432\u0440\u0435\u043C\u0435\u043D\u043D\u043E \u0432\u044B\u0431\u0440\u0430\u043D\u044B \u043F\u0430\u043F\u043A\u0430 \u0438 \u0435\u0451 \u0441\u043E\u0434\u0435\u0440\u0436\u0438\u043C\u043E\u0435. \u041E\u0441\u0442\u0430\u0432\u044C\u0442\u0435 \u043F\u0430\u043F\u043A\u0443 \u0446\u0435\u043B\u0438\u043A\u043E\u043C \u0418\u041B\u0418 \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u0435 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0438, \u0447\u0442\u043E\u0431\u044B \u043D\u0435 \u0432\u044B\u0432\u043E\u0434\u0438\u0442\u044C \u0438\u0445 \u0434\u0432\u0430\u0436\u0434\u044B.");
    }
}

// All Forms objects stay behind object/reflection boundaries. In particular,
// no Form, Control, IWin32Window, Font or IHandle<T> is a compile-time type here.
internal static class RuntimeForms
{
    private static Assembly forms;
    private static readonly object formsLock = new object();
    internal static Type FormType(string name)
    {
        lock (formsLock)
        {
            if (forms == null) forms = SharedFormsAssembly.Load();
            return forms.GetType("System.Windows.Forms." + name, true);
        }
    }
    internal static object New(string name) { return Activator.CreateInstance(FormType(name)); }
    internal static object Get(object target, string name)
    { return target.GetType().GetProperty(name).GetValue(target, null); }
    internal static void Set(object target, string name, object value)
    { target.GetType().GetProperty(name).SetValue(target, value, null); }
    internal static void SetEnum(object target, string name, string value)
    {
        PropertyInfo property = target.GetType().GetProperty(name);
        property.SetValue(target, Enum.Parse(property.PropertyType, value), null);
    }
    internal static void SetValue(object target, string name, params object[] arguments)
    {
        PropertyInfo property = target.GetType().GetProperty(name);
        property.SetValue(target, Activator.CreateInstance(property.PropertyType, arguments), null);
    }
    internal static void SetColor(object target, string name, int red, int green, int blue)
    {
        // Resolve Color from the control property without a compile-time Drawing reference.
        PropertyInfo property = target.GetType().GetProperty(name);
        MethodInfo fromArgb = property.PropertyType.GetMethod("FromArgb", new Type[] { typeof(int), typeof(int), typeof(int) });
        property.SetValue(target, fromArgb.Invoke(null, new object[] { red, green, blue }), null);
    }
    internal static object SetPngImage(object target, string base64, int width, int height)
    {
        // Obtain Image/Bitmap from the actual Forms property, without a Drawing reference.
        // Decode and resize entirely in memory; the independent bitmap outlives the stream.
        PropertyInfo property = target.GetType().GetProperty("Image");
        Type imageType = property.PropertyType;
        MethodInfo fromStream = imageType.GetMethod("FromStream", new Type[] { typeof(Stream) });
        Type bitmapType = imageType.Assembly.GetType("System.Drawing.Bitmap", true);
        object original = null, scaled = null;
        using (MemoryStream stream = new MemoryStream(Convert.FromBase64String(base64), false))
        {
            try
            {
                original = fromStream.Invoke(null, new object[] { stream });
                scaled = Activator.CreateInstance(bitmapType, new object[] { original, width, height });
                property.SetValue(target, scaled, null);
                return scaled;
            }
            catch { Dispose(scaled); throw; }
            finally { Dispose(original); }
        }
    }
    internal static object Call(object target, string name, params object[] arguments)
    {
        try
        {
            return target.GetType().InvokeMember(name,
                BindingFlags.InvokeMethod | BindingFlags.Public | BindingFlags.Instance,
                null, target, arguments);
        }
        catch (TargetInvocationException ex)
        { throw new InvalidOperationException(target.GetType().FullName + "." + name + ": " + ActualMessage(ex), ex.InnerException ?? ex); }
    }
    internal static string ActualMessage(Exception ex)
    {
        while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
        return ex.Message;
    }
    internal static string ErrorDetails(Exception error)
    {
        // Keep the original exception chain: a Forms/reflection wrapper must not
        // hide the NX error code or the message from the failed operation.
        List<string> details = new List<string>();
        for (Exception current = error; current != null; current = current.InnerException)
        {
            if (current is TargetInvocationException && current.InnerException != null) continue;
            string description = current.GetType().FullName + ": " + current.Message;
            try
            {
                PropertyInfo nativeCode = current.GetType().GetProperty("NativeErrorCode");
                if (nativeCode != null && nativeCode.PropertyType == typeof(int))
                {
                    int nativeError = (int)nativeCode.GetValue(current, null);
                    description += "\n\u041A\u043E\u0434 Win32: " + nativeError.ToString(CultureInfo.InvariantCulture);
                    if (nativeError == 1410)
                    {
                        description += "\n\u041A\u043E\u043D\u0444\u043B\u0438\u043A\u0442 \u043E\u043A\u043E\u043D\u043D\u044B\u0445 \u043A\u043B\u0430\u0441\u0441\u043E\u0432. \u041F\u043E\u043B\u043D\u043E\u0441\u0442\u044C\u044E \u0437\u0430\u043A\u0440\u043E\u0439\u0442\u0435 NX \u0438 \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u0435 \u0441\u043A\u0440\u0438\u043F\u0442 \u0432 \u043D\u043E\u0432\u043E\u043C \u0441\u0435\u0430\u043D\u0441\u0435.";
                        string[] frames = (current.StackTrace ?? "").Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        if (frames.Length > 0) description += "\n" + String.Join("\n", frames, 0, Math.Min(6, frames.Length));
                    }
                }
                PropertyInfo code = current.GetType().GetProperty("ErrorCode");
                if (code != null && code.PropertyType == typeof(int))
                    description += "\n\u041A\u043E\u0434 \u043E\u0448\u0438\u0431\u043A\u0438: " + ((int)code.GetValue(current, null)).ToString(CultureInfo.InvariantCulture);
            }
            catch { /* The original message is sufficient if a code cannot be read. */ }
            if (!details.Contains(description)) details.Add(description);
        }
        return String.Join("\n\n", details.ToArray());
    }
    internal static void ReportFailure(object owner, string text, string caption, Exception original)
    {
        // Do not call NXMessageBox here: NX can throw "User abort" while showing
        // the error, replacing the actual exception with a second one.
        // No NX abort flags are cleared and no operation is retried.
        for (Exception current = original; current != null; current = current.InnerException)
            if (current is WorkOffsetException)
            {
                try { using (PostprocessErrorDialog dialog = new PostprocessErrorDialog(text, caption)) dialog.ShowDialog(owner); return; }
                catch { break; } // Reporting must never hide the original failure.
            }
        IntPtr handle = IntPtr.Zero;
        try { if (owner != null) handle = (IntPtr)Get(owner, "Handle"); } catch { }
        try
        {
            // MB_OK | MB_ICONERROR | MB_TASKMODAL | MB_SETFOREGROUND.
            if (MessageBoxW(handle, text, caption, 0x00012010U) != 0) return;
            if (handle != IntPtr.Zero && MessageBoxW(IntPtr.Zero, text, caption, 0x00012010U) != 0) return;
        }
        catch { /* WinForms is a fallback only if the native window cannot open. */ }
        try { Message(null, text, caption, "OK", "Error", "Button1"); }
        catch
        {
            // If both UI paths fail, NX's journal host still receives the original
            // problem and saved-copy status, never just the reporting failure.
            throw new InvalidOperationException(text, original);
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint flags);

    internal static void Add(object parent, object child)
    { Call(Get(parent, "Controls"), "Add", child); }
    internal static void On(object target, string eventName, EventHandler handler)
    { target.GetType().GetEvent(eventName).AddEventHandler(target, handler); }
    internal static void Dispose(object target)
    { IDisposable disposable = target as IDisposable; if (disposable != null) disposable.Dispose(); }
    internal static object CreateOwner()
    {
        IntPtr handle = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
        if (handle == IntPtr.Zero) return null;
        object owner = New("NativeWindow");
        Call(owner, "AssignHandle", handle);
        return owner;
    }
    internal static void ReleaseOwner(object owner)
    { if (owner != null) Call(owner, "ReleaseHandle"); }
    internal static string Show(object dialog, object owner)
    { return (owner == null ? Call(dialog, "ShowDialog") : Call(dialog, "ShowDialog", owner)).ToString(); }
    internal static string Message(object owner, string text, string caption, string buttons, string icon, string defaultButton)
    {
        object b = Enum.Parse(FormType("MessageBoxButtons"), buttons);
        object i = Enum.Parse(FormType("MessageBoxIcon"), icon);
        object d = Enum.Parse(FormType("MessageBoxDefaultButton"), defaultButton);
        object[] args = owner == null ? new object[] { text, caption, b, i, d } :
            new object[] { owner, text, caption, b, i, d };
        try
        {
            object result = FormType("MessageBox").InvokeMember("Show",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.InvokeMethod, null, null, args);
            return result.ToString();
        }
        catch (TargetInvocationException ex)
        { throw new InvalidOperationException(ActualMessage(ex), ex.InnerException ?? ex); }
    }
}

internal sealed class PostprocessErrorDialog : IDisposable
{
    private readonly object window = RuntimeForms.New("Form");
    internal PostprocessErrorDialog(string text, string caption)
    {
        RuntimeForms.Set(window, "Text", caption);
        RuntimeForms.SetValue(window, "ClientSize", 880, 540);
        RuntimeForms.SetValue(window, "MinimumSize", 640, 360);
        RuntimeForms.SetValue(window, "Padding", 14);
        RuntimeForms.SetValue(window, "AutoScaleDimensions", 96F, 96F);
        RuntimeForms.SetEnum(window, "AutoScaleMode", "Dpi");
        RuntimeForms.SetEnum(window, "StartPosition", "CenterParent");
        RuntimeForms.Set(window, "ShowInTaskbar", false);
        object details = RuntimeForms.New("TextBox");
        RuntimeForms.Set(details, "Multiline", true);
        RuntimeForms.Set(details, "ReadOnly", true);
        RuntimeForms.Set(details, "WordWrap", false);
        RuntimeForms.Set(details, "Text", text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        RuntimeForms.SetEnum(details, "ScrollBars", "Both");
        RuntimeForms.SetEnum(details, "Dock", "Fill");
        object footer = RuntimeForms.New("Panel");
        RuntimeForms.Set(footer, "Height", 52);
        RuntimeForms.SetValue(footer, "Padding", 0, 10, 0, 0);
        RuntimeForms.SetEnum(footer, "Dock", "Bottom");
        RuntimeForms.Add(window, details); RuntimeForms.Add(window, footer);
        object close = RuntimeForms.New("Button");
        RuntimeForms.Set(close, "Text", "\u0417\u0430\u043A\u0440\u044B\u0442\u044C");
        RuntimeForms.Set(close, "Width", 110);
        RuntimeForms.SetEnum(close, "Dock", "Right");
        RuntimeForms.SetEnum(close, "DialogResult", "Cancel");
        RuntimeForms.Add(footer, close); RuntimeForms.Set(window, "CancelButton", close);
        object copy = RuntimeForms.New("Button");
        RuntimeForms.Set(copy, "Text", "\u0421\u043A\u043E\u043F\u0438\u0440\u043E\u0432\u0430\u0442\u044C \u0434\u0430\u043D\u043D\u044B\u0435 \u043E\u0448\u0438\u0431\u043A\u0438");
        RuntimeForms.Set(copy, "Width", 260);
        RuntimeForms.SetEnum(copy, "Dock", "Left");
        RuntimeForms.Add(footer, copy);
        RuntimeForms.On(copy, "Click", delegate
        {
            try
            {
                RuntimeForms.FormType("Clipboard").InvokeMember("SetText", BindingFlags.Public | BindingFlags.Static | BindingFlags.InvokeMethod,
                    null, null, new object[] { caption + "\r\n\r\n" + text });
                RuntimeForms.Set(copy, "Text", "\u0421\u043A\u043E\u043F\u0438\u0440\u043E\u0432\u0430\u043D\u043E");
            }
            catch
            {
                RuntimeForms.Message(window, "\u0411\u0443\u0444\u0435\u0440 \u043E\u0431\u043C\u0435\u043D\u0430 \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u0435\u043D. \u0412\u044B\u0434\u0435\u043B\u0438\u0442\u0435 \u0442\u0435\u043A\u0441\u0442 \u043E\u0448\u0438\u0431\u043A\u0438 \u0438 \u0441\u043A\u043E\u043F\u0438\u0440\u0443\u0439\u0442\u0435 Ctrl+C.",
                    ScriptInfo.WindowTitle("\u041A\u043E\u043F\u0438\u0440\u043E\u0432\u0430\u043D\u0438\u0435"), "OK", "Warning", "Button1");
            }
        });
    }
    internal string ShowDialog(object owner) { return RuntimeForms.Show(window, owner); }
    public void Dispose() { RuntimeForms.Dispose(window); }
}

internal sealed class MachineChoice
{
    public MachineTarget Target;
    public ExternalDriveSelection ExternalDrive;
    public string[] ProgramExtensions;
    public CamSetup.OutputUnits Units;
    public FanucBinMode BinMode;
    public int BinSizeMB;
    public bool SaveToProject;
    public bool AssignNames;
    public string[] ProgramNames;
    public int[] ProgramCallOrder; // null = no added calls; indices follow Jobs/ProgramNames.
    public int[] WorkOffsets; // null = disabled; manual fixture numbers 1-6, in user order.
}

internal sealed class ProgramFolderEntry
{
    internal NCGroup Group;
    internal string Path;
    internal int ParentIndex, EndIndex;
    internal bool IsProgram, HasOperations, HasNestedProgram, HasPrograms, Checked;
    internal readonly List<CamObject> Operations = new List<CamObject>();
    internal bool HasOutput { get { return IsProgram && Operations.Count > 0; } }
}

internal static class ProgramFolderCatalog
{
    internal static List<ProgramFolderEntry> Read(NCGroup root)
    {
        if (root == null) throw new InvalidOperationException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D \u043A\u043E\u0440\u0435\u043D\u044C \u0434\u0435\u0440\u0435\u0432\u0430 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C NX.");
        List<ProgramFolderEntry> result = new List<ProgramFolderEntry>();
        Walk(root, "", -1, -1, new HashSet<Tag>(), result);
        return result;
    }
    private static int Walk(NCGroup group, string path, int parentIndex, int programOwner,
        HashSet<Tag> seen, List<ProgramFolderEntry> result)
    {
        if (!seen.Add(group.Tag)) throw new InvalidOperationException("\u041F\u043E\u0432\u0442\u043E\u0440\u043D\u0430\u044F \u0438\u043B\u0438 \u0446\u0438\u043A\u043B\u0438\u0447\u0435\u0441\u043A\u0430\u044F \u0441\u0441\u044B\u043B\u043A\u0430 \u0432 \u0434\u0435\u0440\u0435\u0432\u0435 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C NX.");
        ProgramFolderEntry entry = new ProgramFolderEntry();
        entry.Group = group; entry.Path = parentIndex < 0 ? group.Name : path; entry.ParentIndex = parentIndex;
        entry.IsProgram = parentIndex >= 0 && (group.Name ?? "").StartsWith("O", StringComparison.OrdinalIgnoreCase);
        int index = result.Count; result.Add(entry);
        if (entry.IsProgram) programOwner = index;
        foreach (CamObject member in group.GetMembers())
        {
            if (member is NXOpen.CAM.Operation)
            {
                entry.HasOperations = true;
                // An operation belongs to its nearest O-program folder only.
                if (programOwner >= 0) result[programOwner].Operations.Add(member);
            }
            NCGroup child = member as NCGroup;
            if (child == null) continue;
            string childPath = path.Length == 0 ? child.Name : path + " / " + child.Name;
            int childIndex = Walk(child, childPath, index, programOwner, seen, result);
            ProgramFolderEntry childEntry = result[childIndex];
            entry.HasOperations |= childEntry.HasOperations;
            entry.HasNestedProgram |= childEntry.IsProgram || childEntry.HasNestedProgram;
            entry.HasPrograms |= childEntry.HasPrograms;
        }
        entry.HasPrograms |= entry.HasOutput;
        entry.EndIndex = result.Count;
        return index;
    }
    internal static List<ProgramJob> BuildJobs(List<ProgramFolderEntry> entries)
    {
        List<ProgramJob> jobs = new List<ProgramJob>();
        foreach (ProgramFolderEntry entry in entries)
        {
            if (!entry.Checked || !entry.HasOutput) continue;
            ProgramJob job = new ProgramJob();
            job.Group = entry.Group; job.GroupPath = entry.Path;
            // Normal O-programs keep their original group and group events.
            // A nested O-program is a separate output; never post its operations twice.
            job.WholeGroup = !entry.HasNestedProgram;
            if (job.WholeGroup) job.Objects.Add(entry.Group);
            else job.Objects.AddRange(entry.Operations);
            jobs.Add(job);
        }
        return jobs;
    }
}

// The only menu surface is a local WebView2 document. The native popup owns
// focus, resizing, the NX modal boundary and the validated WebView2 controller.
public sealed class PostWebPanel
{
    private const string LocalPage="https://postprocessing.nx.invalid/panel";
    private IntPtr window,container,environment,controller,web,ownerWindow;
    private DialogProc handler;
    private WebCallbacks callbacks;
    private readonly List<Hook> hooks=new List<Hook>();
    private readonly Queue<string> requests=new Queue<string>();
    private string stage="\u0441\u043E\u0437\u0434\u0430\u043D\u0438\u0435 \u043E\u043A\u043D\u0430",html;
    private Exception problem;
    private bool closing,ready,done,comStarted,blockedOwner,controllerRequested,presented,placing,manualSize;
    private const uint Wake=0x8000+141, Drag=Wake+1;
    private const int wantedW=1080,wantedH=724;
    private Rect dragStart;
    private int nextPoll;
    private bool parked,filtered,resumed,replaceHost,replacedHost;
    private int invalidHostAt;

        private static class WarmView
        {
            private static readonly IntPtr User=(IntPtr)unchecked((int)0x80000001);
            private const string Pref=@"Software\NXOpen-Scripts\WebView2";
            private const string Name="KeepAlive";
            internal static int Choice(){
                uint value=0,bytes=4,type;
                return RegGetValueW(User,Pref,Name,16,out type,ref value,ref bytes)==0&&type==4&&bytes==4&&value<=1?(int)value:-1;
            }
            internal static bool Choose(string choice){
                if(choice!="0"&&choice!="1")return false;
                uint value=choice=="1"?1u:0u;
                if(RegSetKeyValueW(User,Pref,Name,4,ref value,4)!=0||Choice()!=value)return false;
                if(value==0)RetireCard();
                return true;
            }
            private static void RetireCard(){
                IntPtr ev=OpenEventW(2,false,@"Local\NXOpenScripts.WV2.DropCard."+GetCurrentProcessId());
                if(ev!=IntPtr.Zero){try{SetEvent(ev);}finally{CloseHandle(ev);}}
            }
            private static Guid cls=new Guid("00000323-0000-0000-c000-000000000046");
            private static Guid tableId=new Guid("00000146-0000-0000-c000-000000000046");
            private static Guid envId=new Guid("b96d755e-0319-4e92-a296-23436f46a1fc");
            private static Guid ctrlId=new Guid("4d00c0d1-9434-4eb6-8078-8697a560334f");
            private static string Key {get{return "NX_SCRIPTS_WV2_1_"+GetCurrentProcessId()+"_"+GetCurrentThreadId();}}
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Register(IntPtr t,IntPtr obj,ref Guid iid,out uint id);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Revoke(IntPtr t,uint id);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Retrieve(IntPtr t,uint id,ref Guid iid,out IntPtr obj);
            private static bool OnThread(IntPtr hwnd){
                uint pid;
                return hwnd!=IntPtr.Zero&&GetWindowThreadProcessId(hwnd,out pid)==GetCurrentThreadId()&&pid==GetCurrentProcessId();
            }
            private static void Finish(IntPtr table,uint first,uint second){
                if(table==IntPtr.Zero)return;
                if(second!=0)Method<Revoke>(table,4)(table,second);
                if(first!=0)Method<Revoke>(table,4)(table,first);
                Marshal.Release(table);
            }
            private static void Drop(IntPtr host){RemovePropW(host,Key);DestroyWindow(host);}
            private static void Memory(IntPtr view,int level){
                Guid iid=new Guid("6921f954-79b0-437f-a997-c85811897c68");IntPtr v19;
                if(Method<Query>(view,0)(view,ref iid,out v19)<0)return;
                try{Method<IntOp>(v19,120)(v19,level);}finally{Marshal.Release(v19);}
            }
            internal static bool Park(IntPtr owner,IntPtr env,IntPtr ctrl,IntPtr view){
                if(!OnThread(owner)||Choice()!=1||env==IntPtr.Zero||ctrl==IntPtr.Zero||view==IntPtr.Zero)return false;
                if(GetEnvironmentVariableW(Key,null,0)!=0)return false;
                IntPtr host=CreateWindowExW(0x08000080,"STATIC","",0x80000000u,0,0,1,1,owner,
                    IntPtr.Zero,GetModuleHandleW(null),IntPtr.Zero);
                if(host==IntPtr.Zero)return false;
                IntPtr table=IntPtr.Zero;
                uint first=0,second=0;bool parked=false;
                try{
                    if(Method<IntOp>(ctrl,4)(ctrl,0)<0||Method<PutPtr>(ctrl,22)(ctrl,host)<0||
                       Method<StringOp>(view,5)(view,"about:blank")<0)return false;
                    Memory(view,1);
                    if(CoCreateInstance(ref cls,IntPtr.Zero,1,ref tableId,out table)<0)return false;
                    if(Method<Register>(table,3)(table,env,ref envId,out first)<0||
                       Method<Register>(table,3)(table,ctrl,ref ctrlId,out second)<0||
                       !SetPropW(host,Key,new IntPtr((long)second)))return false;
                    parked=SetEnvironmentVariableW(Key,host.ToInt64()+":"+first+":"+second);
                    if(parked)RetireCard();
                    return parked;
                }finally{
                    Finish(table,parked?0:first,parked?0:second);
                    if(!parked)Drop(host);
                }
            }
            internal static bool Read(out IntPtr host,out uint first,out uint second){
                host=IntPtr.Zero;first=second=0;
                StringBuilder buf=new StringBuilder(100);
                uint n=GetEnvironmentVariableW(Key,buf,100);
                if(n==0||n>=100)return false;
                string[] parts=buf.ToString().Split(':');uint id;
                if(parts.Length!=3||!UInt32.TryParse(parts[0],out id)||!UInt32.TryParse(parts[1],out first)||
                   !UInt32.TryParse(parts[2],out second)||id==0||first==0||second==0)return false;
                host=new IntPtr((long)id);
                return OnThread(host)&&GetPropW(host,Key).ToInt64()==second;
            }
            internal static bool Take(IntPtr parent,out IntPtr env,out IntPtr ctrl,out IntPtr view){
                env=ctrl=view=IntPtr.Zero;
                IntPtr host,table=IntPtr.Zero,previous;uint first,second;
                if(!Read(out host,out first,out second)||!SetEnvironmentVariableW(Key,null))return false;
                bool restored=false;
                try{
                    if(Choice()!=1||!OnThread(parent)){
                        if(CoCreateInstance(ref cls,IntPtr.Zero,1,ref tableId,out table)>=0)
                            Method<Retrieve>(table,5)(table,second,ref ctrlId,out ctrl);
                        return false;
                    }
                    if(CoCreateInstance(ref cls,IntPtr.Zero,1,ref tableId,out table)<0||
                       Method<Retrieve>(table,5)(table,first,ref envId,out env)<0||
                       Method<Retrieve>(table,5)(table,second,ref ctrlId,out ctrl)<0||
                       Method<GetPtr>(ctrl,21)(ctrl,out previous)<0||previous!=host||
                       Method<PutPtr>(ctrl,22)(ctrl,parent)<0||Method<NoArgs>(ctrl,23)(ctrl)<0||
                       Method<GetPtr>(ctrl,25)(ctrl,out view)<0||view==IntPtr.Zero)return false;
                    Memory(view,0);
                    restored=true;
                    return true;
                }finally{
                    if(!restored){
                        if(ctrl!=IntPtr.Zero){Method<NoArgs>(ctrl,24)(ctrl);Marshal.Release(ctrl);}
                        if(view!=IntPtr.Zero)Marshal.Release(view);
                        if(env!=IntPtr.Zero)Marshal.Release(env);
                        env=ctrl=view=IntPtr.Zero;
                    }
                    Finish(table,first,second);
                    Drop(host);
                    CoUninitialize(); // The caller has its own initialization on this same STA.
                }
            }
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegGetValueW(IntPtr key,string sub,string value,uint flags,out uint type,ref uint data,ref uint size);
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegSetKeyValueW(IntPtr key,string sub,string value,uint type,ref uint data,uint size);
            [DllImport("ole32.dll",ExactSpelling=true)]private static extern int CoCreateInstance(ref Guid cls,IntPtr outer,uint flags,ref Guid iid,out IntPtr result);
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern uint GetCurrentProcessId();
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern uint GetCurrentThreadId();
            [DllImport("user32.dll",ExactSpelling=true)]private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
            [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern uint GetEnvironmentVariableW(string name,StringBuilder buf,uint size);
            [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetEnvironmentVariableW(string name,string value);
            [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr OpenEventW(uint access,bool inherit,string name);
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern bool SetEvent(IntPtr ev);
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern bool CloseHandle(IntPtr h);
            [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetPropW(IntPtr h,string key,IntPtr value);
            [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr GetPropW(IntPtr h,string key);
            [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr RemovePropW(IntPtr h,string key);
        }


    internal bool Run(object owner)
    {
        IntPtr parent=owner==null?IntPtr.Zero:(IntPtr)RuntimeForms.Get(owner,"Handle");
        using(var hostDpi=new DpiContext())
        {
            try
            {
                Open(parent);
                int started=Environment.TickCount;
                nextPoll=started;
                if(SetTimer(window,(UIntPtr)23,75,IntPtr.Zero)==UIntPtr.Zero)
                    throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u044C \u0442\u0430\u0439\u043C\u0435\u0440 \u043E\u043A\u043D\u0430.");
                Start();
                while(!done && !closing)
                {
                    if(replaceHost && unchecked(Environment.TickCount-invalidHostAt)>=250 && problem==null)
                    {
                        replaceHost=false;replacedHost=true;
                        ReleaseBrowser(false);controllerRequested=false;resumed=false;
                        if(container!=IntPtr.Zero && IsWindow(container))DestroyWindow(container);
                        container=IntPtr.Zero;Start();continue;
                    }
                    // A stale controller may fail asynchronously. Retry cold only
                    // before any project data has reached this document.
                    if(problem!=null || (resumed&&!ready&&unchecked(Environment.TickCount-started)>6000))
                    {
                        if(!resumed || ready)break;
                        resumed=false;ReleaseBrowser(false);controllerRequested=false;
                        requests.Clear();problem=null;started=Environment.TickCount;
                        StartCold();continue;
                    }
                    if(!ready && unchecked(Environment.TickCount-started)>45000)
                        throw new TimeoutException("WebView2 \u043D\u0435 \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u043B\u0441\u044F \u0437\u0430 45 \u0441\u0435\u043A\u0443\u043D\u0434. \u042D\u0442\u0430\u043F: "+stage);
                    if(stalledAt!=0&&unchecked(Environment.TickCount-stalledAt)>15000)throw new TimeoutException("\u041E\u043A\u043D\u043E WebView2 \u043D\u0435 \u043E\u0442\u0432\u0435\u0447\u0430\u0435\u0442.");
                    if(requests.Count!=0)
                    {
                        // No browser callback or window procedure on the stack here.
                        // All calls into NX stay on the original journal thread.
                        string raw=requests.Dequeue();
                        try { using(hostDpi.Original()) Dispatch(raw); }
                        catch(Exception ex)
                        {
                            if(!ready)throw;
                            Emit("error",RuntimeForms.ActualMessage(ex));
                        }
                        continue;
                    }
                    if(scan!=null && unchecked(Environment.TickCount-nextPoll)>=0)
                    {
                        nextPoll=unchecked(Environment.TickCount+90);
                        try { PollMachines(); }
                        catch(Exception ex) { StopScan();Emit("error",RuntimeForms.ActualMessage(ex)); }
                    }
                    Msg m;int code=GetMessageW(out m,IntPtr.Zero,0,0);
                    if(code<0)throw new InvalidOperationException("\u041E\u0448\u0438\u0431\u043A\u0430 \u043E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u0438 \u0441\u043E\u043E\u0431\u0449\u0435\u043D\u0438\u0439 Windows.");
                    if(code==0){PostQuitMessage(m.wParam.ToInt32());closing=true;break;}
                    TranslateMessage(ref m);DispatchMessageW(ref m);
                }
                if(problem!=null)throw new InvalidOperationException("WebView2, \u044D\u0442\u0430\u043F \u00AB"+stage+"\u00BB. "+problem.Message,problem);
                return !closing && Choice!=null && done;
            }
            finally
            {
                closing=true;StopScan();
                try
                {
                    if(window!=IntPtr.Zero)KillTimer(window,(UIntPtr)23);
                    ReleaseOwner();
                    Shutdown();
                }
                finally
                {
                    if(callbacks!=null)callbacks.Detach();
                    ForgetMenu();
                    frame.Dispose();
                    if(window!=IntPtr.Zero&&IsWindow(window))DestroyWindow(window);
                    GC.KeepAlive(handler);GC.KeepAlive(callbacks);
                    if(comStarted){comStarted=false;if(!parked)CoUninitialize();}
                }
            }
        }
    }
    private void Open(IntPtr owner)
    {
        ownerWindow=owner;handler=Handle;
        html=Document.Replace("__VERSION__",ScriptInfo.SCRIPT_VERSION).Replace("__AUTHOR__",ScriptInfo.Author);
                    callbacks=new WebCallbacks(GotEnvironment,GotController,
                delegate(IntPtr args){if(ReadString(args,3)!=LocalPage)Check(Method<IntOp>(args,8)(args,1));},
                delegate(IntPtr args){Check(Method<IntOp>(args,6)(args,1));},
                BrowserProcess,Message,Resource,Failed);
            int com=CoInitializeEx(IntPtr.Zero,2);if(com<0)throw new InvalidOperationException("\u0414\u043B\u044F WebView2 \u0442\u0440\u0435\u0431\u0443\u0435\u0442\u0441\u044F \u043E\u0441\u043D\u043E\u0432\u043D\u043E\u0439 \u043F\u043E\u0442\u043E\u043A \u0438\u043D\u0442\u0435\u0440\u0444\u0435\u0439\u0441\u0430 NX (STA).",Marshal.GetExceptionForHR(com));
            comStarted=true;
            using(var ms=new MemoryStream())using(var wr=new BinaryWriter(ms,Encoding.Unicode)){
                wr.Write(0x82040840u);wr.Write(0u);wr.Write((ushort)0);wr.Write((short)0);wr.Write((short)0);wr.Write((short)280);wr.Write((short)145);
                wr.Write((ushort)0);wr.Write((ushort)0);W(wr,ScriptInfo.WindowTitle(""));wr.Write((ushort)9);W(wr,"Segoe UI");
                var pin=GCHandle.Alloc(ms.ToArray(),GCHandleType.Pinned);
                try{if(CreateDialogIndirectParamW(IntPtr.Zero,pin.AddrOfPinnedObject(),owner,handler,IntPtr.Zero)==IntPtr.Zero)
                    throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0441\u043E\u0437\u0434\u0430\u0442\u044C \u043E\u043A\u043D\u043E WebView2 (Win32 "+Marshal.GetLastWin32Error()+").");}finally{pin.Free();}
            }
            Frame.UseCustomOutline(window);
                if(ownerWindow!=IntPtr.Zero){uint d=GetDpiForWindow(ownerWindow);if(d!=0)dpi=(int)d;}

        PlaceOnScreen();BlockOwner();
    }
    private void Message(IntPtr args)
    {
        if(closing||done||ReadString(args,3)!=LocalPage)return;
        string raw=ReadString(args,5);
        if(String.IsNullOrEmpty(raw))return;
        if(raw.Length>8000000||requests.Count>=256)throw new InvalidOperationException("\u0421\u043B\u0438\u0448\u043A\u043E\u043C \u043C\u043D\u043E\u0433\u043E \u0434\u0430\u043D\u043D\u044B\u0445 \u043E\u0442 \u043C\u0435\u043D\u044E.");
        if(raw.StartsWith("drag|",StringComparison.Ordinal))
        {
            int hit;
            if(Int32.TryParse(raw.Substring(5),out hit)&&hit>=0&&hit<=8)
                PostMessageW(window,Drag,(IntPtr)hit,IntPtr.Zero);
            return;
        }
        requests.Enqueue(raw);
        PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);
    }
    private void Failed(Exception ex)
    {
        if(closing)return;
        if(problem==null)problem=ex;
        if(window!=IntPtr.Zero)PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);
    }
    private IntPtr Handle(IntPtr hwnd,uint msg,IntPtr w,IntPtr l)
    {
        try
        {
            if(msg==0x83){SetWindowLongPtrW(hwnd,0,IntPtr.Zero);return (IntPtr)1;}
            if(msg==0x110){window=hwnd;return IntPtr.Zero;}
            if(msg==2){closing=true;done=true;ReleaseOwner();window=IntPtr.Zero;return IntPtr.Zero;}
            if(closing||window==IntPtr.Zero)return IntPtr.Zero;
            if(msg==Wake || (msg==0x113&&w.ToInt64()==23))return (IntPtr)1;
            if(msg==0x10||(msg==0x111&&(w.ToInt64()&65535)==2)){done=true;return (IntPtr)1;}
            if(msg==0x232){manualSize=false;KillTimer(hwnd,(UIntPtr)24);sizeTimerPending=false;FitFrame();return (IntPtr)1;}
            if(msg==0x7e&&presented&&!placing&&!manualSize){PlaceOnScreen();SizeWeb();return IntPtr.Zero;}
                            if(msg==0x84&&presented){Rect b;if(GetWindowRect(hwnd,out b)){
                    int x=unchecked((short)l.ToInt64())-b.left,y=unchecked((short)(l.ToInt64()>>16))-b.top;
                    int hit=FrameHit(b,x,y);
                    SetWindowLongPtrW(hwnd,0,(IntPtr)hit);return (IntPtr)1;}}
                if(msg==0x14){
                    Rect area;GetClientRect(hwnd,out area);IntPtr brush=GetStockObject(18);
                    uint old=SetDCBrushColor(w,0x00FAF6F7u);
                    try{PaintRim(w,ref area,brush);}finally{SetDCBrushColor(w,old);}
                    SetWindowLongPtrW(hwnd,0,(IntPtr)1);return (IntPtr)1;}
                if(msg==0x18){frame.Show(presented&&w!=IntPtr.Zero);return IntPtr.Zero;}
                if(msg==3||msg==0x47){if(presented)frame.Move(hwnd);if(controller!=IntPtr.Zero)Check(Method<NoArgs>(controller,23)(controller));return IntPtr.Zero;}
                if(msg==5){SizeWeb();if(!placing){if(!manualSize)FitFrame();else if(!sizeTimerPending){sizeTimerPending=true;SetTimer(hwnd,(UIntPtr)24,25,IntPtr.Zero);}}return IntPtr.Zero;}
                if(msg==0x24&&presented){Limits(l);return (IntPtr)1;}
                if(msg==0x231&&presented){manualSize=GetWindowRect(hwnd,out dragStart);return IntPtr.Zero;}
                if(msg==0x113&&w.ToInt64()==24){KillTimer(hwnd,(UIntPtr)24);sizeTimerPending=false;FitFrame();return (IntPtr)1;}
                if(msg==0x2e0&&presented&&!placing){dpi=(int)(w.ToInt64()&65535);Rect b=(Rect)Marshal.PtrToStructure(l,typeof(Rect));
                    b=Bounds(true,b);placing=true;try{SetWindowPos(hwnd,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14);FitFrame();}finally{placing=false;}return (IntPtr)1;}
                if(msg==Drag&&presented&&ready){PixelPoint pt;if(GetCursorPos(out pt)){
                    ReleaseCapture();SendMessageW(hwnd,0x112,(IntPtr)(w==IntPtr.Zero?0xf012:0xf000+w.ToInt32()),(IntPtr)((pt.X&65535)|((pt.Y&65535)<<16)));}return (IntPtr)1;}

        }
        catch(Exception e){Failed(e);}
        return IntPtr.Zero;
    }
            private sealed class DpiContext : IDisposable
        {
            private IntPtr previous;
            internal DpiContext():this((IntPtr)(-4)){}
            private DpiContext(IntPtr target){
                if(target==IntPtr.Zero)return;
                try{previous=SetThreadDpiAwarenessContext(target);}catch(EntryPointNotFoundException){}
            }
            internal DpiContext Original(){return new DpiContext(previous);}
            public void Dispose(){if(previous!=IntPtr.Zero)SetThreadDpiAwarenessContext(previous);}
        }
        private bool OnScreen(){
            Rect b;
            return IsWindow(window)&&IsWindowVisible(window)&&!IsIconic(window)&&GetWindowRect(window,out b)
                &&b.W>0&&b.H>0&&MonitorFromRect(ref b,0)!=IntPtr.Zero;
        }
        private void BlockOwner(){
            if(closing||done||problem!=null)return;
            if(!presented||!OnScreen()||!IsWindowEnabled(window))
                throw new InvalidOperationException("\u041E\u043A\u043D\u043E \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u0438\u0440\u043E\u0432\u0430\u043D\u0438\u044F \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u043E \u043D\u0430 \u044D\u043A\u0440\u0430\u043D\u0435.");
            if(ownerWindow!=IntPtr.Zero&&!blockedOwner&&IsWindowEnabled(ownerWindow)){
                blockedOwner=true;EnableWindow(ownerWindow,false);
            }
        }
        private void ReleaseOwner()
        {
            if(blockedOwner){blockedOwner=false;if(IsWindow(ownerWindow)){EnableWindow(ownerWindow,true);SetActiveWindow(ownerWindow);}}
        }
        private static void W(BinaryWriter w,string s){w.Write(Encoding.Unicode.GetBytes(s));w.Write((ushort)0);}
        private readonly Frame frame=new Frame();private int dpi=96;
        private static Rect Work(IntPtr monitor)
        {
            MonitorData m=new MonitorData();m.Size=Marshal.SizeOf(typeof(MonitorData));
            if(!GetMonitorInfoW(monitor,ref m))throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0438\u0442\u044C \u0440\u0430\u0431\u043E\u0447\u0443\u044E \u043E\u0431\u043B\u0430\u0441\u0442\u044C \u043C\u043E\u043D\u0438\u0442\u043E\u0440\u0430.");
            return m.Work;
        }
        private static int Px(int dip,int d){return (dip*d+48)/96;}
        private Rect Bounds(bool hasAnchor,Rect b)
        {
            IntPtr monitor=hasAnchor?MonitorFromRect(ref b,2):MonitorFromWindow(ownerWindow,2);
            Rect area=Work(monitor),a=b;
            if(!hasAnchor&&(ownerWindow==IntPtr.Zero||!GetWindowRect(ownerWindow,out a)))a=area;
            return FitToWorkArea(area,a,hasAnchor,wantedW,wantedH,dpi);
        }
        internal static Rect FitToWorkArea(Rect area,Rect a,bool hasAnchor,int wantedW,int wantedH,int dpi)
        {
            int w=Math.Min(Math.Max(1,area.W-8),Px(wantedW,dpi)),h=Math.Min(Math.Max(1,area.H-8),Px(wantedH,dpi));
            int x=Math.Max(area.left,Math.Min(area.right-w,hasAnchor?a.left:a.left+(a.W-w)/2));
            int y=Math.Max(area.top,Math.Min(area.bottom-h,hasAnchor?a.top:a.top+(a.H-h)/2));
            return new Rect{left=x,top=y,right=x+w,bottom=y+h};
        }
        private void PlaceOnScreen(){
            placing=true;
            try{
                if(IsIconic(window))ShowWindow(window,9);
                // A monitor may have gone away while NX owned selection. Retry centred on NX once.
                for(int attempt=0;attempt<2;attempt++){
                    bool anchor=false;
                    Rect b=Bounds(anchor,new Rect());
                    if(!SetWindowPos(window,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14))continue;
                    uint d=GetDpiForWindow(window);
                    if(d!=0&&(int)d!=dpi){
                        dpi=(int)d;b=Bounds(anchor,new Rect());
                        if(!SetWindowPos(window,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14))continue;
                    }
                    ShowWindow(window,5);
                    if(!OnScreen())continue;
                    presented=true;FitFrame();frame.Show(true);SetActiveWindow(window);return;
                }
                throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0440\u0430\u0437\u043C\u0435\u0441\u0442\u0438\u0442\u044C \u043C\u0435\u043D\u044E \u043D\u0430 \u0434\u043E\u0441\u0442\u0443\u043F\u043D\u043E\u043C \u043C\u043E\u043D\u0438\u0442\u043E\u0440\u0435.");
            }finally{placing=false;}
        }
        private bool fitting,sizeTimerPending;private void FitFrame()
        {
            if(!presented||fitting)return;Rect b;fitting=true;
            try{if(GetWindowRect(window,out b))frame.Fit(window,b.W,b.H,Math.Max(2,Px(24,dpi)),0xCFCAD8);}
            finally{fitting=false;}
        }
        private int ResizeRim(){return Math.Max(2,Px(5,dpi));}
        private int FrameHit(Rect b,int x,int y){
            int rim=ResizeRim(),corner=Px(23,dpi);
            bool left=x<rim,right=x>=b.W-rim,top=y<rim,bottom=y>=b.H-rim;
            if((left||top)&&x<corner&&y<corner)return 13;
            if((right||top)&&x>=b.W-corner&&y<corner)return 14;
            if((left||bottom)&&x<corner&&y>=b.H-corner)return 16;
            if((right||bottom)&&x>=b.W-corner&&y>=b.H-corner)return 17;
            return left?10:right?11:top?12:bottom?15:1;
        }
        private void SizeWeb(){Rect r;GetClientRect(window,out r);if(r.W<=0||r.H<=0)return;
            
            // The native outline clips the whole HWND. Hit targets lie over the page; they need no painted gutter.
            if(container!=IntPtr.Zero)SetWindowPos(container,IntPtr.Zero,0,0,r.W,r.H,0x14);
            if(controller!=IntPtr.Zero)Check(Method<BoundsOp>(controller,6)(controller,r));}
        private void Limits(IntPtr l)
        {
            var limits=(MinMax)Marshal.PtrToStructure(l,typeof(MinMax));var area=Work(MonitorFromWindow(window,2));
            limits.minSize.X=Math.Min(area.W,Px(660,dpi));limits.minSize.Y=Math.Min(area.H,Px(475,dpi));
            limits.maxSize.X=area.W;limits.maxSize.Y=area.H;Marshal.StructureToPtr(limits,l,false);
        }
        private void Start()
        {
            stage="\u0437\u0430\u0433\u0440\u0443\u0437\u043A\u0430 WebView2 Runtime";Rect r;GetClientRect(window,out r);
            container=CreateWindowExW(0,"STATIC","",0x56000000u,0,0,r.W,r.H,window,IntPtr.Zero,GetModuleHandleW(null),IntPtr.Zero);
            if(container==IntPtr.Zero)throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043E\u0442\u043A\u0440\u044B\u0442\u044C \u0434\u043E\u0447\u0435\u0440\u043D\u0435\u0435 \u043E\u043A\u043D\u043E WebView2.");
            if(WarmView.Take(container,out environment,out controller,out web)){
                controllerRequested=true;resumed=true;
                try{BindDocument(controller);return;}
                catch(Exception){ReleaseBrowser(false);controllerRequested=false;resumed=false;}
            }
            StartCold();
        }
        private void StartCold(){
            string folder=IOPath.Combine(SharedRoot(),"NXOpen-Scripts","DXF","WebView2");
            IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,typeof(IEnvDone));
            try{Check(Loader.Create(null,folder,IntPtr.Zero,cb));}finally{Marshal.Release(cb);}
        }
        private void GotEnvironment(int hr,IntPtr env)
        {
            if(closing||problem!=null)return;if(hr<0)throw new InvalidOperationException("Microsoft Edge WebView2 Runtime \u043D\u0435 \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u043B\u0441\u044F (0x"+hr.ToString("X8")+"). \u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435, \u0447\u0442\u043E \u0443\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D WebView2 Runtime x64 \u0438 \u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430 \u043F\u0430\u043F\u043A\u0430 LocalAppData.",Marshal.GetExceptionForHR(hr));if(env==IntPtr.Zero)throw new InvalidOperationException("WebView2 Runtime \u043D\u0435 \u0443\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D.");
            stage="\u043F\u043E\u0434\u043A\u043B\u044E\u0447\u0435\u043D\u0438\u0435 \u0434\u043E\u0447\u0435\u0440\u043D\u0435\u0433\u043E \u043E\u043A\u043D\u0430";Marshal.AddRef(env);environment=env;RequestControllerWhenVisible();
        }
        private void RequestControllerWhenVisible(){
            if(environment==IntPtr.Zero||controllerRequested||closing||!IsWindowVisible(window))return;
            controllerRequested=true;IntPtr env=environment;
            IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,typeof(ICtrlDone));
            try{Check(Method<NewControl>(env,3)(env,container,cb));}finally{Marshal.Release(cb);}
        }
        private void GotController(int hr,IntPtr c)
        {
            if(closing||problem!=null){if(hr>=0&&c!=IntPtr.Zero)Method<NoArgs>(c,24)(c);return;}
            // A rapid close/reopen can race the prior browser teardown.
            // Leave the COM callback before replacing the child HWND once.
            if(hr==unchecked((int)0x80070578) && !replacedHost && !ready)
            {
                replaceHost=true;invalidHostAt=Environment.TickCount;
                PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);return;
            }
            if(hr<0)throw new InvalidOperationException("\u041A\u043E\u043D\u0442\u0440\u043E\u043B\u043B\u0435\u0440 WebView2 \u043D\u0435 \u043F\u043E\u0434\u043A\u043B\u044E\u0447\u0438\u043B\u0441\u044F \u043A \u043E\u043A\u043D\u0443 NX (0x"+hr.ToString("X8")+").",Marshal.GetExceptionForHR(hr));
            if(c==IntPtr.Zero)throw new InvalidOperationException("WebView2 \u043D\u0435 \u0441\u043E\u0437\u0434\u0430\u043B \u043A\u043E\u043D\u0442\u0440\u043E\u043B\u043B\u0435\u0440.");Marshal.AddRef(c);controller=c;
            Check(Method<GetPtr>(c,25)(c,out web));
            BindDocument(c);
        }
        private void BindDocument(IntPtr c){
            // Match the HTML canvas even while Chromium composites the first frame (A,R,G,B in memory).
            Guid iid=new Guid("c979903e-d4ca-4228-92eb-47ee3fa96eab");IntPtr c2;
            if(Method<Query>(c,0)(c,ref iid,out c2)>=0){try{Method<IntOp>(c2,27)(c2,unchecked((int)0xfbf7f8ff));}finally{Marshal.Release(c2);}}
            IntPtr settings;Check(Method<GetPtr>(web,3)(web,out settings));
            try{foreach(int i in new[]{8,10,12,14,16,18,20})Check(Method<IntOp>(settings,i)(settings,0));}finally{Marshal.Release(settings);}
            stage="\u0437\u0430\u0433\u0440\u0443\u0437\u043A\u0430 HTML \u0438\u0437 \u043F\u0430\u043C\u044F\u0442\u0438";Attach(55,typeof(IResource));Check(Method<Filter>(web,57)(web,"*",0));filtered=true;
            Attach(7,typeof(INav));Attach(44,typeof(INewWindow));Attach(25,typeof(IProcess));Attach(34,typeof(IMessage));
            SizeWeb();Check(Method<IntOp>(c,4)(c,1));Check(Method<StringOp>(web,5)(web,LocalPage));
        }
        private void Resource(IntPtr args)
        {
            IntPtr request=IntPtr.Zero,response=IntPtr.Zero,stream=IntPtr.Zero;
            try{
                Check(Method<GetPtr>(args,3)(args,out request));bool allowed=ReadString(request,3)==LocalPage;
                
                byte[] data=Encoding.UTF8.GetBytes(allowed?html:"");stream=SHCreateMemStream(data,(uint)data.Length);
                if(stream==IntPtr.Zero&&data.Length>0)throw new OutOfMemoryException();
                Check(Method<MakeResponse>(environment,4)(environment,stream,allowed?200:404,allowed?"OK":"Not Found",
                    "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff",out response));
                Check(Method<PutPtr>(args,5)(args,response));if(allowed)stage="\u0437\u0430\u043F\u0443\u0441\u043A JavaScript \u043D\u0430 \u043B\u043E\u043A\u0430\u043B\u044C\u043D\u043E\u0439 \u0441\u0442\u0440\u0430\u043D\u0438\u0446\u0435";
            }finally{if(request!=IntPtr.Zero)Marshal.Release(request);if(response!=IntPtr.Zero)Marshal.Release(response);if(stream!=IntPtr.Zero)Marshal.Release(stream);}
        }
        [DllImport("shlwapi.dll",ExactSpelling=true)]private static extern IntPtr SHCreateMemStream(byte[] data,uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int PutPtr(IntPtr obj,IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Filter(IntPtr obj,[MarshalAs(UnmanagedType.LPWStr)]string uri,int context);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int MakeResponse(IntPtr env,IntPtr stream,int status,[MarshalAs(UnmanagedType.LPWStr)]string reason,[MarshalAs(UnmanagedType.LPWStr)]string headers,out IntPtr response);
        private struct Hook{internal int remove;internal long token;}
        private void Attach(int slot,Type type){IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,type);try{long t;Check(Method<Subscribe>(web,slot)(web,cb,out t));hooks.Add(new Hook{remove=slot+1,token=t});}finally{Marshal.Release(cb);}}
        private void Shutdown(){ReleaseBrowser(done&&ready&&problem==null);}
        private void ReleaseBrowser(bool allowIdle)
        {
            bool clean=true;
            if(web!=IntPtr.Zero){
                foreach(Hook h in hooks)if(Method<Unsubscribe>(web,h.remove)(web,h.token)<0)clean=false;
                hooks.Clear();
                if(filtered){filtered=false;if(Method<Filter>(web,58)(web,"*",0)<0)clean=false;}
            }
            if(allowIdle&&clean){
                try{parked=WarmView.Park(ownerWindow,environment,controller,web);}
                catch(Exception){parked=false;}
            }
            if(!parked&&controller!=IntPtr.Zero)Method<NoArgs>(controller,24)(controller);
            if(web!=IntPtr.Zero){Marshal.Release(web);web=IntPtr.Zero;}if(controller!=IntPtr.Zero){Marshal.Release(controller);controller=IntPtr.Zero;}if(environment!=IntPtr.Zero){Marshal.Release(environment);environment=IntPtr.Zero;}
        }
        private static void Check(int h){if(h<0)Marshal.ThrowExceptionForHR(h);}
        private static string ReadString(IntPtr obj,int slot){IntPtr p=IntPtr.Zero;try{if(Method<GetPtr>(obj,slot)(obj,out p)<0||p==IntPtr.Zero)return null;return Marshal.PtrToStringUni(p);}finally{if(p!=IntPtr.Zero)Marshal.FreeCoTaskMem(p);}}
        private static T Method<T>(IntPtr obj,int slot) where T:class
        {return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),IntPtr.Size*slot),typeof(T));}
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Query(IntPtr self,ref Guid iid,out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int NewControl(IntPtr self,IntPtr parent,IntPtr cb);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetPtr(IntPtr self,out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int IntOp(IntPtr self,int n);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int BoundsOp(IntPtr self,Rect b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int NoArgs(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int StringOp(IntPtr self,[MarshalAs(UnmanagedType.LPWStr)]string text);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Subscribe(IntPtr self,IntPtr cb,out long token);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Unsubscribe(IntPtr self,long token);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate IntPtr DialogProc(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]internal delegate int MakeEnvironment(
            [MarshalAs(UnmanagedType.LPWStr)]string browser,[MarshalAs(UnmanagedType.LPWStr)]string folder,IntPtr options,IntPtr callback);
        private static class Loader
        {
            private const string Hash="462b36fd1be6ca9f7563466a89e57c41ef4a4def3e0a84fa885d203aea4a3aaf";
            private static readonly object Gate=new object();private static MakeEnvironment cached;
            internal static MakeEnvironment Create{get{lock(Gate){if(cached==null)cached=Load();return cached;}}}
            private const int LoaderBytes=165968;
            // Windows CNG keeps the same SHA-256 check without an optional journal assembly.
            [DllImport("bcrypt.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
            private static extern int BCryptOpenAlgorithmProvider(out IntPtr provider,string algorithm,IntPtr implementation,uint flags);
            [DllImport("bcrypt.dll",ExactSpelling=true)]
            private static extern int BCryptHash(IntPtr provider,IntPtr secret,uint secretBytes,[In]byte[] input,uint size,[Out]byte[] output,uint outputSize);
            [DllImport("bcrypt.dll",ExactSpelling=true)]
            private static extern int BCryptCloseAlgorithmProvider(IntPtr provider,uint flags);
            private static void CheckHashStatus(int status)
            {
                if(status<0)throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0432\u0435\u0440\u0438\u0442\u044C SHA-256 \u0437\u0430\u0433\u0440\u0443\u0437\u0447\u0438\u043A\u0430 WebView2 (\u043A\u043E\u0434 Windows 0x"+status.ToString("X8")+").");
            }
            private static bool MatchesLoader(byte[] bytes)
            {
                if(bytes.Length!=LoaderBytes)return false;
                IntPtr provider;
                CheckHashStatus(BCryptOpenAlgorithmProvider(out provider,"SHA256",IntPtr.Zero,0));
                try{
                    byte[] hash=new byte[32];
                    CheckHashStatus(BCryptHash(provider,IntPtr.Zero,0,bytes,(uint)bytes.Length,hash,(uint)hash.Length));
                    return String.Equals(BitConverter.ToString(hash).Replace("-",""),Hash,StringComparison.OrdinalIgnoreCase);
                }finally{BCryptCloseAlgorithmProvider(provider,0);}
            }
            private static bool MatchesLoader(FileStream f)
            {
                if(f.Length!=LoaderBytes)return false;
                byte[] bytes=new byte[LoaderBytes];
                for(int offset=0;offset<bytes.Length;){
                    int read=f.Read(bytes,offset,bytes.Length-offset);if(read==0)return false;offset+=read;
                }
                return MatchesLoader(bytes);
            }
            private static MakeEnvironment OpenDLL(string file)
            {
                IntPtr module=LoadLibraryExW(file,IntPtr.Zero,0x00000800|0x00000100);
                if(module==IntPtr.Zero)return null;
                IntPtr fn=GetProcAddress(module,"CreateCoreWebView2EnvironmentWithOptions");
                return fn==IntPtr.Zero?null:(MakeEnvironment)Marshal.GetDelegateForFunctionPointer(fn,typeof(MakeEnvironment));
            }
            private static MakeEnvironment Load()
            {
                if(IntPtr.Size!=8)throw new PlatformNotSupportedException("\u0422\u0440\u0435\u0431\u0443\u0435\u0442\u0441\u044F 64-\u0440\u0430\u0437\u0440\u044F\u0434\u043D\u0430\u044F \u0432\u0435\u0440\u0441\u0438\u044F NX.");
                string dll=IOPath.GetFullPath(IOPath.Combine(IOPath.GetDirectoryName(typeof(Session).Assembly.Location),"..","WebView2Loader.dll"));
                if(File.Exists(dll)){MakeEnvironment installed=OpenDLL(dll);if(installed!=null)return installed;}
                string shared=IOPath.Combine(new string[]{SharedRoot(),
                    "NXOpen-Scripts","DXF","WebView2SDK",Hash.Substring(0,16),"WebView2Loader.dll"});
                if(File.Exists(shared))
                    using(var input=new FileStream(shared,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        if(!MatchesLoader(input))throw new InvalidDataException("\u041D\u0435 \u043F\u0440\u043E\u0439\u0434\u0435\u043D\u0430 \u043F\u0440\u043E\u0432\u0435\u0440\u043A\u0430 \u043E\u0431\u0449\u0435\u0433\u043E \u0437\u0430\u0433\u0440\u0443\u0437\u0447\u0438\u043A\u0430 WebView2.");
                        MakeEnvironment verified=OpenDLL(shared);if(verified!=null)return verified;
                    }
                throw new InvalidOperationException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D WebView2Loader.dll \u0432 NXBIN \u0438\u043B\u0438 \u0432 \u043E\u0431\u0449\u0435\u043C \u043A\u0430\u0442\u0430\u043B\u043E\u0433\u0435 \u0430\u043F\u0434\u0435\u0439\u0442\u0435\u0440\u0430 NX.");
            }
        }

        private sealed class Frame : IDisposable
        {
            private IntPtr rim;
            private int width,height,radius,edge=-1;
            internal static void UseCustomOutline(IntPtr hwnd)
            {
                // This popup paints its own perimeter. Do not let DWM draw or clip a second one on Windows 11.
                uint none=0xfffffffeu, noSystemRounding=1;
                DwmSetWindowAttribute(hwnd,34,ref none,4);             // DWMWA_BORDER_COLOR / DWMWA_COLOR_NONE
                DwmSetWindowAttribute(hwnd,33,ref noSystemRounding,4); // DWMWA_WINDOW_CORNER_PREFERENCE / DWMWCP_DONOTROUND
                // Older supported Windows versions return E_INVALIDARG; the region and native outline still work.
            }
            [DllImport("dwmapi.dll",ExactSpelling=true)]private static extern int DwmSetWindowAttribute(IntPtr hwnd,uint attribute,ref uint value,uint size);
            internal void Move(IntPtr owner)
            {
                Rect b;
                if (rim != IntPtr.Zero && GetWindowRect(owner, out b))
                    SetWindowPos(rim, IntPtr.Zero, b.left, b.top, 0, 0, 0x215);
            }
            internal void Show(bool visible)
            {
                if (rim != IntPtr.Zero)
                    ShowWindow(rim, visible ? 8 : 0);
            }
            public void Dispose()
            {
                if (rim != IntPtr.Zero)
                {
                    DestroyWindow(rim);
                    rim = IntPtr.Zero;
                }

                width = height = radius = 0;
                edge = -1;
            }
            internal void Fit(IntPtr owner, int w, int h, int r, int colour)
            {
                if (w < 2 * r || h < 2 * r || r < 1)
                    return;
                if (width == w && height == h && radius == r && colour == edge)
                {
                    Move(owner);
                    return;
                }

                Rect b;
                if (!GetWindowRect(owner, out b))
                    return;
                if (rim == IntPtr.Zero)
                    rim = CreateWindowExW(0x080800a0u, "STATIC", "", 0x80000000u, b.left, b.top, w, h, owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
                IntPtr region = IntPtr.Zero;
                bool smooth = rim != IntPtr.Zero && Rasterize(w, h, r, colour, b.left, b.top, out region);
                if (!smooth)
                {
                    Dispose();
                    region = CreateRoundRectRgn(0, 0, w + 1, h + 1, r * 2, r * 2);
                }

                if (region != IntPtr.Zero && SetWindowRgn(owner, region, true) == 0)
                    DeleteObject(region);
                width = w;
                height = h;
                radius = r;
                edge = colour;
                Show(IsWindowVisible(owner));
            }
            private static int Pixel(int colour, int coverage)
            {
                int a = (coverage * 255 + 32) / 64;
                return unchecked(a << 24) | (((((colour >> 16) & 255) * a + 127) / 255) << 16)
                    | (((((colour >> 8) & 255) * a + 127) / 255) << 8) | (((colour & 255) * a + 127) / 255);
            }
            private static int Corner(int x, int y, int r, int colour, bool backed)
            {
                int covered = 0;
                for (int sy = 0; sy < 8; sy++)
                    for (int sx = 0; sx < 8; sx++)
                    {
                        double xx = x + (sx + .5) / 8, yy = y + (sy + .5) / 8;
                        double dx = r - xx, dy = r - yy, d = dx * dx + dy * dy;
                        if (d <= r * r && (!backed || xx < 1 || yy < 1 || d > (r - 1) * (r - 1)))
                            covered++;
                    }

                return Pixel(colour, covered);
            }
            private bool Rasterize(int w, int h, int r, int colour, int left, int top, out IntPtr shape)
            {
                shape = IntPtr.Zero;
                BitmapHeader info = BitmapHeader.For(w, h);
                IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bits, bitmap = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
                IntPtr prev = IntPtr.Zero, clip = IntPtr.Zero, row = IntPtr.Zero;
                try
                {
                    if (dc == IntPtr.Zero || bitmap == IntPtr.Zero || bits == IntPtr.Zero)
                        return false;
                    prev = SelectObject(dc, bitmap);
                    clip = CreateRectRgn(0, r, w, h - r);
                    row = CreateRectRgn(0, 0, 0, 0);
                    if (clip == IntPtr.Zero || row == IntPtr.Zero)
                        return false;
                    int[] pixels = new int[checked(w * h)];
                    int solid = Pixel(colour, 64);
                    for (int x = r; x < w - r; x++)
                    {
                        pixels[x] = solid;
                        pixels[(h - 1) * w + x] = solid;
                    }

                    for (int y = r; y < h - r; y++)
                    {
                        pixels[y * w] = solid;
                        pixels[y * w + w - 1] = solid;
                    }

                    for (int y = 0; y < r; y++)
                    {
                        int inset = (int)Math.Ceiling(r - Math.Sqrt(r * (double)r - (r - y) * (double)(r - y)));
                        if (!SetRectRgn(row, inset, y, w - inset, y + 1) || CombineRgn(clip, clip, row, 2) == 0 || !SetRectRgn(row, inset, h - 1 - y, w - inset, h - y) || CombineRgn(clip, clip, row, 2) == 0)
                            return false;
                        for (int x = 0; x < r; x++)
                        {
                            int pixel = Corner(x, y, r, colour, x >= inset);
                            pixels[y * w + x] = pixels[y * w + w - 1 - x] = pixels[(h - 1 - y) * w + x] = pixels[(h - 1 - y) * w + w - 1 - x] = pixel;
                        }
                    }

                    Marshal.Copy(pixels, 0, bits, pixels.Length);
                    PixelPoint dst = new PixelPoint
                    {
                        X = left,
                        Y = top
                    }, size = new PixelPoint
                    {
                        X = w,
                        Y = h
                    }, src = new PixelPoint();
                    Blend blend = new Blend
                    {
                        Alpha = 255,
                        Format = 1
                    };
                    if (!UpdateLayeredWindow(rim, IntPtr.Zero, ref dst, ref size, dc, ref src, 0, ref blend, 2))
                        return false;
                    shape = clip;
                    clip = IntPtr.Zero;
                    return true;
                }
                finally
                {
                    if (row != IntPtr.Zero)
                        DeleteObject(row);
                    if (clip != IntPtr.Zero)
                        DeleteObject(clip);
                    if (prev != IntPtr.Zero)
                        SelectObject(dc, prev);
                    if (bitmap != IntPtr.Zero)
                        DeleteObject(bitmap);
                    if (dc != IntPtr.Zero)
                        DeleteDC(dc);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)] internal struct Rect {internal int left,top,right,bottom; internal int W{get{return right-left;}} internal int H{get{return bottom-top;}}}
        [StructLayout(LayoutKind.Sequential)] private struct PixelPoint {internal int X,Y;}
        [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
        {
            internal uint Size; internal int Width,Height; internal ushort Planes,Bits;
            internal uint Compression,ImageBytes; internal int Xppm,Yppm; internal uint Colors,ImportantColors;
            internal static BitmapHeader For(int w,int h){return new BitmapHeader{Size=40,Width=w,Height=-h,Planes=1,Bits=32};}
        }
        [StructLayout(LayoutKind.Sequential)] private struct MonitorData
        {internal int Size;internal Rect Monitor,Work;internal uint Flags;}
        [StructLayout(LayoutKind.Sequential,Pack=1)] private struct Blend {internal byte Op,Flags,Alpha,Format;}
        [StructLayout(LayoutKind.Sequential)] private struct Msg {internal IntPtr hwnd;internal uint message;internal IntPtr wParam,lParam;internal uint time;internal PixelPoint pt;internal uint priv;}
        [StructLayout(LayoutKind.Sequential)] private struct MinMax {internal PixelPoint reserved,max,maxPos,minSize,maxSize;}
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern int GetMessageW(out Msg msg,IntPtr hwnd,uint first,uint last);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool TranslateMessage(ref Msg msg);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr DispatchMessageW(ref Msg msg);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern void PostQuitMessage(int code);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern int GetSystemMetrics(int key);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr MonitorFromRect(ref Rect b,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool EnableWindow(IntPtr hwnd,bool enable);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetWindowTextW(IntPtr hwnd,string title);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd,int index,IntPtr value);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool ShowWindow(IntPtr hwnd,int cmd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr id,IntPtr module,IntPtr param);
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr GetModuleHandleW(string module);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateRoundRectRgn(int x,int y,int right,int bottom,int w,int h);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
        [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateDIBSection(IntPtr dc,ref BitmapHeader info,uint usage,out IntPtr bits,IntPtr section,uint offset);
        [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateRectRgn(int x,int y,int right,int bottom);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern bool SetRectRgn(IntPtr region,int left,int top,int right,int bottom);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern int CombineRgn(IntPtr dest,IntPtr a,IntPtr b,int op);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr target,ref PixelPoint pos,ref PixelPoint size,IntPtr source,ref PixelPoint origin,uint key,ref Blend blend,uint flags);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll")]private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr GetWindow(IntPtr hwnd,uint cmd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorData data);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr GetStockObject(int index);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern uint SetDCBrushColor(IntPtr dc,uint colour);
        [DllImport("user32.dll",ExactSpelling=true,EntryPoint="FillRect")]private static extern int PaintRim(IntPtr dc,ref Rect area,IntPtr brush);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool GetCursorPos(out PixelPoint point);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool ReleaseCapture();
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SendMessageW(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SetActiveWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool PostMessageW(IntPtr window,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern UIntPtr SetTimer(IntPtr window,UIntPtr id,uint interval,IntPtr proc);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool KillTimer(IntPtr window,UIntPtr id);
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr CreateDialogIndirectParamW(IntPtr module,IntPtr data,IntPtr owner,DialogProc cb,IntPtr arg);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("ole32.dll",ExactSpelling=true,SetLastError=true)]private static extern int CoInitializeEx(IntPtr reserved,uint flags);
        [DllImport("ole32.dll",ExactSpelling=true,SetLastError=true)]private static extern void CoUninitialize();
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr LoadLibraryExW([MarshalAs(UnmanagedType.LPWStr)]string path,IntPtr file,uint flags);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GetProcAddress(IntPtr module,[MarshalAs(UnmanagedType.LPStr)]string name);
    // Public, strongly typed CCWs; every callback catches managed exceptions before returning to the runtime.
    [ComVisible(true), Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnvDone { [PreserveSig] int Invoke(int hr,IntPtr value); }
    [ComVisible(true), Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ICtrlDone { [PreserveSig] int Invoke(int hr,IntPtr value); }
    [ComVisible(true), Guid("9adbe429-f36d-432b-9ddc-f8881fbd76e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INav { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("d4c185fe-c81c-4989-97af-2d3fa7ab5651"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INewWindow { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProcess { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("57213f19-00e6-49fa-8e07-898ea01ecbd2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMessage { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("ab00b74c-15f1-4646-80e8-e76341d25d71"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IResource { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class WebCallbacks : IEnvDone,ICtrlDone,INav,INewWindow,IProcess,IMessage,IResource
    {
        Action<int,IntPtr> env;
        Action<int,IntPtr> ctrl;
        Action<IntPtr> nav;
        Action<IntPtr> popup;
        Action<IntPtr> process;
        Action<IntPtr> message;
        Action<IntPtr> resource;
        Action<Exception> fail;
        internal WebCallbacks(Action<int,IntPtr> env,Action<int,IntPtr> ctrl,Action<IntPtr> nav,Action<IntPtr> popup,Action<IntPtr> process,Action<IntPtr> message,Action<IntPtr> resource,Action<Exception> fail){this.env=env;this.ctrl=ctrl;this.nav=nav;this.popup=popup;this.process=process;this.message=message;this.resource=resource;this.fail=fail;}
        internal void Detach()
        {
            env=delegate(int hr,IntPtr data){};
            ctrl=delegate(int hr,IntPtr data){if(hr>=0&&data!=IntPtr.Zero)Method<NoArgs>(data,24)(data);};
            nav=popup=process=message=resource=delegate(IntPtr data){};
            fail=delegate(Exception ignored){};
        }
        int IEnvDone.Invoke(int hr,IntPtr data){try{env(hr,data);}catch(Exception e){fail(e);}return 0;}
        int ICtrlDone.Invoke(int hr,IntPtr data){try{ctrl(hr,data);}catch(Exception e){fail(e);}return 0;}
        int INav.Invoke(IntPtr sender,IntPtr data){try{nav(data);}catch(Exception e){fail(e);}return 0;}
        int INewWindow.Invoke(IntPtr sender,IntPtr data){try{popup(data);}catch(Exception e){fail(e);}return 0;}
        int IProcess.Invoke(IntPtr sender,IntPtr data){try{process(data);}catch(Exception e){fail(e);}return 0;}
        int IMessage.Invoke(IntPtr sender,IntPtr data){try{message(data);}catch(Exception e){fail(e);}return 0;}
        int IResource.Invoke(IntPtr sender,IntPtr data){try{resource(data);}catch(Exception e){fail(e);}return 0;}
    }

        private enum Page { Programs, Diameter, Mcs, Catalog, Output }
    private Page page;
    private CamSetup setup;
    private NCGroup root;
    private OperationSelectionSnapshot selection;
    private readonly List<ProgramFolderEntry> folders;
    private readonly string configPath;
    private Func<string,string> nxEnv;
    private RouterConfig config;
    private RouterPreferences preferences;
    private List<PostDefinition> catalog;
    private List<ProgramJob> selectedJobs;
    private MachineScan scan;
    private List<MachineTarget> machines;
    private List<ExternalDriveInfo> drives;
    private readonly IExternalDriveProbe driveProbe=new WindowsExternalDriveProbe();
    private PostIniDocument editor;
    private bool editRoots;
    internal string ProjectFile;
    internal string ProjectDirectory="";
    internal List<ProgramJob> Jobs;
    internal PostDefinition[] Posts;
    internal MachineChoice Choice;
    internal bool NumberOperations,UpdateDescriptions,IncludeToolNumbers,AddZmin;

    internal PostWebPanel(CamSetup cam,NCGroup group,OperationSelectionSnapshot selected,
        string path,string project,Func<string,string> env)
    {
        setup=cam;root=group;selection=selected;configPath=path;ProjectFile=project;nxEnv=env;
        folders=ProgramFolderCatalog.Read(root);
    }
    // The page receives only strings, never executable text. Decode individual
    // UTF-8 fields to keep folder names, whitespace and delimiters lossless.
    private void Emit(string command,params string[] fields)
    {
        StringBuilder b=new StringBuilder(command);
        foreach(string field in fields)b.Append('|').Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(field??"")));
        Check(Method<StringOp>(web,33)(web,b.ToString()));
    }
    private static void Require(bool condition,string text)
    { if(!condition)throw new ArgumentException(text); }
    private static bool Bit(string raw)
    { Require(raw=="1"||raw=="0","\u041D\u0435\u0432\u0435\u0440\u043D\u043E\u0435 \u0437\u043D\u0430\u0447\u0435\u043D\u0438\u0435 \u043F\u0435\u0440\u0435\u043A\u043B\u044E\u0447\u0430\u0442\u0435\u043B\u044F.");return raw=="1"; }
    private static int Index(string raw,int count)
    {
        int value;
        Require(Int32.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out value)&&value>=0&&value<count,
            "\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u043F\u043E\u0437\u0438\u0446\u0438\u044E \u0438\u0437 \u0442\u0435\u043A\u0443\u0449\u0435\u0433\u043E \u0441\u043F\u0438\u0441\u043A\u0430.");
        return value;
    }
    private static int[] Order(string raw,int limit)
    {
        if(String.IsNullOrEmpty(raw))return null;
        string[] parts=raw.Split(',');
        int[] order=new int[parts.Length];
        for(int i=0;i<parts.Length;i++)order[i]=Index(parts[i],limit);
        return order;
    }
    private void Tree()
    {
        page=Page.Programs;
        var rows=new List<string>();
        foreach(ProgramFolderEntry e in folders)
            rows.AddRange(new string[]{e.Group.Name??"",e.Path,e.ParentIndex.ToString(),e.EndIndex.ToString(),
                e.HasPrograms?"1":"0",e.HasOutput?e.Operations.Count.ToString():"0"});
        Emit("tree",rows.ToArray());
    }
    private void ReadSelected()
    {
        selectedJobs=selection.BuildJobs(root);
        var rows=new List<string>();
        foreach(ProgramJob j in selectedJobs)
            rows.AddRange(new string[]{j.GroupPath,ProgramNames.DefaultNumber(j.OutputName??j.Group.Name),j.SelectionDescription()});
        Emit("selected",rows.ToArray());
    }
    private void Programs(bool onlySelection,string[] a)
    {
        Require(a.Length>4,"\u041E\u0442\u043C\u0435\u0442\u044C\u0442\u0435 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u044B \u0432 \u0434\u0435\u0440\u0435\u0432\u0435.");
        NumberOperations=Bit(a[0]);UpdateDescriptions=Bit(a[1]);
        IncludeToolNumbers=UpdateDescriptions&&Bit(a[2]);AddZmin=Bit(a[3]);
        if(onlySelection)
        {
            Require(selectedJobs!=null&&a.Length-4==selectedJobs.Count,"\u041F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0432\u044B\u0431\u043E\u0440 \u043E\u043F\u0435\u0440\u0430\u0446\u0438\u0439.");
            string[] entered=new string[selectedJobs.Count];Array.Copy(a,4,entered,0,entered.Length);
            string[] names=ProgramNames.Resolve(new string[entered.Length],entered,"");
            for(int i=0;i<names.Length;i++)selectedJobs[i].OutputName=names[i];
            Jobs=selectedJobs;
        }
        else
        {
            foreach(ProgramFolderEntry e in folders)e.Checked=false;
            for(int i=4;i<a.Length;i++)
            {
                ProgramFolderEntry e=folders[Index(a[i],folders.Count)];
                Require(e.HasOutput,"\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u043D\u0435\u043F\u0443\u0441\u0442\u0443\u044E \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u043D\u0443\u044E \u043F\u0430\u043F\u043A\u0443 \u0441 \u043B\u0430\u0442\u0438\u043D\u0441\u043A\u043E\u0439 O.");e.Checked=true;
            }
            Jobs=ProgramFolderCatalog.BuildJobs(folders);
        }
        Require(Jobs.Count!=0,"\u041D\u0435 \u0432\u044B\u0431\u0440\u0430\u043D\u043E \u043D\u0438 \u043E\u0434\u043D\u043E\u0439 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u044B.");
        Posts=null;
        // Project-wide diameter gate still precedes INI access and any output.
        ToolDiameterInspection diameter=ToolDiameterInspection.Inspect(setup);
        if(!diameter.Passed){page=Page.Diameter;Emit("gate","\u0414\u0438\u0430\u043C\u0435\u0442\u0440\u044B \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430",diameter.Message,diameter.Details());return;}
        InspectMcs();
    }
    private void InspectMcs()
    {
        ProgramMcsInspection check=ProgramMcsInspection.Inspect(Jobs);
        if(!check.Passed){page=Page.Mcs;Emit("mcs",check.ReportFields());return;}
        OpenPosts();
    }
    private void OpenPosts()
    {
        StopScan();
        editor=null;
        if(preferences==null)preferences=RouterPreferences.Load(RouterPreferences.DefaultPath());
        page=Page.Catalog;
        string note="";
        config=null;catalog=new List<PostDefinition>();
        try
        {
            if(!File.Exists(configPath))note="\u0414\u043E\u0431\u0430\u0432\u044C\u0442\u0435 \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440 \u0432 \u0440\u0430\u0437\u0434\u0435\u043B\u0435 \u00AB\u041F\u0443\u0442\u0438 \u043A \u043F\u043E\u0441\u0442\u0430\u043C\u00BB. \u041D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0438 \u0441\u043E\u0445\u0440\u0430\u043D\u044F\u0442\u0441\u044F \u0440\u044F\u0434\u043E\u043C \u0441\u043E \u0441\u043A\u0440\u0438\u043F\u0442\u043E\u043C.";
            else
            {
                config=RouterConfig.Load(configPath,nxEnv);
                catalog=config.GetPosts(nxEnv);
            }
        }
        catch(Exception ex){note=RuntimeForms.ActualMessage(ex);}
        var data=new List<string>{configPath,note,Jobs.Count.ToString()};
        for(int i=0;i<Jobs.Count;i++)
        {
            ProgramJob j=Jobs[i];int previous=-1;
            if(Posts!=null&&Posts.Length==Jobs.Count)
                previous=catalog.FindIndex(delegate(PostDefinition p){return String.Equals(p.Key,Posts[i].Key,StringComparison.OrdinalIgnoreCase);});
            data.AddRange(new string[]{j.OutputName??j.Group.Name,j.GroupPath,j.SelectionDescription(),previous.ToString()});
        }
        foreach(PostDefinition p in catalog)
            data.AddRange(new string[]{p.Name,p.EventFile,p.DefinitionFile,p.DefaultExtension??config.DefaultExtension});
        Emit("catalog",data.ToArray());
    }
    private void OpenOutput(string[] a)
    {
        Require(config!=null&&a.Length==Jobs.Count,"\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u043F\u043E\u0441\u0442 \u0434\u043B\u044F \u043A\u0430\u0436\u0434\u043E\u0439 \u0423\u041F.");
        var chosen=new PostDefinition[a.Length];
        for(int i=0;i<a.Length;i++)chosen[i]=catalog[Index(a[i],catalog.Count)];
        ProgramPostAssignments.Validate(chosen,Jobs.Count);
        string[] ext=ProgramPostAssignments.Extensions(chosen,Jobs.Count,config.DefaultExtension);
        Posts=chosen;
        ProjectDirectory="";
        try{ProjectDirectory=PostFiles.ProjectDirectory(ProjectFile);}catch(Exception){ }
        List<string> data=new List<string>{ProjectDirectory,preferences.SaveToProject?"1":"0",preferences.LastFolder,
            config.BinMode==FanucBinMode.New?"new":"merge",config.BinSizeMB.ToString()};
        for(int i=0;i<Jobs.Count;i++)
            data.AddRange(new string[]{Jobs[i].OutputName??Jobs[i].Group.Name,ext[i],chosen[i].Name});
        drives=null;editor=null;
        StartScan(config);
        page=Page.Output;
        Emit("output",data.ToArray());
    }
    private void StopScan(){if(scan!=null)scan.Stop();scan=null;}
    private void ForgetMenu()
    {
        requests.Clear();html=null;
        setup=null;root=null;selection=null;nxEnv=null;folders.Clear();
        editor=null;selectedJobs=null;config=null;preferences=null;catalog=null;
        machines=null;drives=null;media=null;
        // Only the foreground posting call needs the confirmed output objects.
        if(Choice==null){Jobs=null;Posts=null;ProjectFile=ProjectDirectory="";}
    }
    private void StartScan(RouterConfig loaded)
    {
        StopScan();machines=new List<MachineTarget>();scan=new MachineScan(loaded);nextPoll=Environment.TickCount;
    }
    private void PollMachines()
    {
        if(!scan.Poll())return;
        bool pending=scan.Pending;
        List<string> warnings;
        List<MachineTarget> current=scan.Results(preferences,out warnings);
        machines=current;
        var data=new List<string>{pending?"1":"0",String.Join("\n",warnings.ToArray())};
        foreach(MachineTarget m in current)data.AddRange(new string[]{m.Name,m.DirectoryPath,m.Offline?"1":"0"});
        if(!pending)StopScan();
        Emit("machines",data.ToArray());
    }
    private void Media()
    {
        List<string> warnings;
        drives=ExternalDrives.Scan(driveProbe,out warnings);
        var data=new List<string>{String.Join("\n",warnings.ToArray())};
        foreach(ExternalDriveInfo item in drives)data.AddRange(new string[]{item.Details,item.ReadOnly?"1":"0",item.Root});
        Emit("drives",data.ToArray());
    }
    private ExternalDriveSelection media;
    private void ChooseDrive(string id)
    {
        Require(drives!=null,"\u041E\u0431\u043D\u043E\u0432\u0438\u0442\u0435 \u0441\u043F\u0438\u0441\u043E\u043A \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u0435\u0439.");
        ExternalDriveInfo drive=drives[Index(id,drives.Count)];
        Require(!drive.ReadOnly,"\u041D\u043E\u0441\u0438\u0442\u0435\u043B\u044C \u0434\u043E\u0441\u0442\u0443\u043F\u0435\u043D \u0442\u043E\u043B\u044C\u043A\u043E \u0434\u043B\u044F \u0447\u0442\u0435\u043D\u0438\u044F.");
        media=new ExternalDriveSelection(drive,driveProbe);
        Emit("usb",media.Caption,media.Root);
    }
    private void ConfirmOutput(string[] a)
    {
        Require(a.Length>=8&&editor==null,"\u0417\u0430\u0432\u0435\u0440\u0448\u0438\u0442\u0435 \u0440\u0435\u0434\u0430\u043A\u0442\u0438\u0440\u043E\u0432\u0430\u043D\u0438\u0435 \u043D\u0430\u0441\u0442\u0440\u043E\u0435\u043A.");
        string kind=a[0],path=a[1];
        bool save=Bit(a[2]),assign=Bit(a[3]);
        FanucBinMode bin=a[4]=="new"?FanucBinMode.New:a[4]=="merge"?FanucBinMode.Merge:FanucBinMode.Off;
        Require(bin!=FanucBinMode.Off||a[4]=="off","\u0423\u043A\u0430\u0436\u0438\u0442\u0435 \u0440\u0435\u0436\u0438\u043C BIN.");
        int size=bin==FanucBinMode.Off?config.BinSizeMB:Index(a[5],2049);
        if(bin!=FanucBinMode.Off)Require(size>=1,"\u0420\u0430\u0437\u043C\u0435\u0440 BIN \u0434\u043E\u043B\u0436\u0435\u043D \u0431\u044B\u0442\u044C \u043E\u0442 1 \u0434\u043E 2048 \u041C\u0411.");
        int[] calls=Order(a[6],Jobs.Count), offsets=Order(a[7],7);
        WorkOffsetPrograms.Validate(offsets);
        string[] original=new string[Jobs.Count],entered=assign?new string[Jobs.Count]:null;
        Require(a.Length==8+(assign?Jobs.Count:0),"\u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u043D\u0430\u0437\u043D\u0430\u0447\u0435\u043D\u043D\u044B\u0435 \u043D\u043E\u043C\u0435\u0440\u0430 \u0423\u041F.");
        for(int i=0;i<Jobs.Count;i++)
        {
            original[i]=Jobs[i].OutputName??Jobs[i].Group.Name;
            if(assign)entered[i]=a[8+i];
        }
        string[] names=ProgramNames.Resolve(original,entered,"");
        ProgramCallChain.Targets(names,calls);
        string[] ext=ProgramPostAssignments.Extensions(Posts,Jobs.Count,config.DefaultExtension);
        for(int i=0;i<names.Length;i++)PostFiles.ValidateLeaf(names[i]+ext[i]);
        MachineTarget target=null;ExternalDriveSelection chosenMedia=null;
        if(kind=="machine")
            target=machines.Find(delegate(MachineTarget t){return !t.Offline && String.Equals(t.DirectoryPath,path,StringComparison.OrdinalIgnoreCase);});
        else if(kind=="folder"&&path.Length>0&&path==preferences.LastFolder)
            target=new MachineTarget("\u0412\u044B\u0431\u0440\u0430\u043D\u043D\u0430\u044F \u043F\u0430\u043F\u043A\u0430",preferences.LastFolder);
        else if(kind=="usb"&&media!=null&&path==media.Root)
        {
            media.EnsurePresent();chosenMedia=media;target=new MachineTarget(media.Caption,media.Root);
        }
        Require(target!=null&&!target.Offline,"\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0443\u044E \u043F\u0430\u043F\u043A\u0443 \u0434\u043B\u044F \u0432\u044B\u0432\u043E\u0434\u0430.");
        if(save)ProjectDirectory=PostFiles.ProjectDirectory(ProjectFile);
        if(!MachineScan.Accessible(target.DirectoryPath))
        {
            if(kind=="machine"){StartScan(config);Emit("lost");}
            throw new DirectoryNotFoundException("\u041F\u0430\u043F\u043A\u0430 \u0432\u044B\u0432\u043E\u0434\u0430 \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430:\n"+target.DirectoryPath);
        }
        if(preferences.SaveToProject!=save)preferences.Save(save);
        Choice=new MachineChoice{Target=target,ExternalDrive=chosenMedia,ProgramExtensions=ext,
            Units=CamSetup.OutputUnits.PostDefined,BinMode=bin,BinSizeMB=size,SaveToProject=save,
            AssignNames=assign,ProgramNames=names,ProgramCallOrder=calls,WorkOffsets=offsets};
        done=true;
    }

    private string Pick(string kind,string initial)
    {
        bool folder=kind=="folder" || kind=="root";
        Require(folder||kind=="tcl"||kind=="def","\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u0442\u0438\u043F \u0444\u0430\u0439\u043B\u0430.");
        object dialog=RuntimeForms.New(folder?"FolderBrowserDialog":"OpenFileDialog");
        object native=RuntimeForms.New("NativeWindow");
        try
        {
            RuntimeForms.Call(native,"AssignHandle",window);
            if(folder)
            {
                RuntimeForms.Set(dialog,"Description",ScriptInfo.WindowTitle(kind=="root"?"\u041F\u0430\u043F\u043A\u0430 \u0441\u043E \u0441\u0442\u0430\u043D\u043A\u0430\u043C\u0438":"\u041F\u0430\u043F\u043A\u0430 \u0432\u044B\u0432\u043E\u0434\u0430"));
                var use=dialog.GetType().GetProperty("UseDescriptionForTitle");
                if(use!=null&&use.CanWrite)use.SetValue(dialog,true,null);
                RuntimeForms.Set(dialog,"ShowNewFolderButton",kind=="folder");
                // Do not send a stale network path to the shell when VPN access is unavailable.
                if(kind=="folder"&&!String.IsNullOrEmpty(initial)&&MachineScan.Accessible(initial))
                    RuntimeForms.Set(dialog,"SelectedPath",initial);
            }
            else
            {
                RuntimeForms.Set(dialog,"Title",ScriptInfo.WindowTitle("\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 "+kind.ToUpperInvariant()));
                RuntimeForms.Set(dialog,"Filter",kind.ToUpperInvariant()+" (*."+kind+")|*."+kind);
                RuntimeForms.Set(dialog,"RestoreDirectory",true);
                RuntimeForms.Set(dialog,"CheckFileExists",true);
                string start=IOPath.GetDirectoryName(configPath);
                if(!String.IsNullOrWhiteSpace(initial))
                {
                    try{
                        string path=RouterConfig.ResolvePath(initial,start,nxEnv);
                        if(MachineScan.Accessible(IOPath.GetDirectoryName(path)))start=IOPath.GetDirectoryName(path);
                    }catch(ArgumentException){}
                }
                RuntimeForms.Set(dialog,"InitialDirectory",start);
            }
            if(RuntimeForms.Show(dialog,native)!="OK")return "";
            string result=IOPath.GetFullPath((string)RuntimeForms.Get(dialog,folder?"SelectedPath":"FileName"));
            if(!folder)Require(File.Exists(result)&&String.Equals(IOPath.GetExtension(result),"."+kind,StringComparison.OrdinalIgnoreCase),"\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u0444\u0430\u0439\u043B ."+kind);
            return result;
        }
        finally {RuntimeForms.Dispose(dialog);RuntimeForms.ReleaseOwner(native);}
    }
    private void OpenEditor(bool roots)
    {
        editRoots=roots;editor=new PostIniDocument(configPath);
        var data=new List<string>{roots?"root":"post",configPath};
        if(roots)
            foreach(MachineRootEntry e in editor.MachineRoots)data.AddRange(new string[]{e.Name,e.DirectoryPath,""});
        else
            foreach(PostPathEntry e in editor.Posts)data.AddRange(new string[]{e.Name,e.Tcl,e.Def});
        Emit("editor",data.ToArray());
    }
    private void SaveEditor(string[] a)
    {
        Require(editor!=null&&a.Length%4==0,"\u041E\u0442\u043A\u0440\u043E\u0439\u0442\u0435 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0438 \u0437\u0430\u043D\u043E\u0432\u043E.");
        var used=new HashSet<int>();
        var roots=new List<MachineRootEntry>();
        var posts=new List<PostPathEntry>();
        for(int i=0;i<a.Length;i+=4)
        {
            int j=a[i]==""?-1:Index(a[i],editRoots?editor.MachineRoots.Count:editor.Posts.Count);
            Require(j<0||used.Add(j),"\u041F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F \u0441\u0442\u0440\u043E\u043A\u0430 \u043D\u0430\u0441\u0442\u0440\u043E\u0435\u043A.");
            if(editRoots)
                roots.Add(new MachineRootEntry{Name=a[i+1],DirectoryPath=a[i+2],Original=j<0?null:editor.MachineRoots[j].Original});
            else
                posts.Add(new PostPathEntry{Name=a[i+1],Tcl=a[i+2],Def=a[i+3],Original=j<0?null:editor.Posts[j].Original});
        }
        // Preserve the original snapshot on validation failure and reject concurrent INI changes.
        if(editRoots)
        {
            var old=editor.MachineRoots.ToArray();
            editor.MachineRoots.Clear();editor.MachineRoots.AddRange(roots);
            try{editor.SaveMachineRoots(nxEnv);}
            catch{editor.MachineRoots.Clear();editor.MachineRoots.AddRange(old);throw;}
            config=editor.UpdatedConfig;editor=null;StartScan(config);Emit("rootsSaved");
        }
        else
        {
            var old=editor.Posts.ToArray();
            editor.Posts.Clear();editor.Posts.AddRange(posts);
            try{editor.Save(nxEnv);}
            catch{editor.Posts.Clear();editor.Posts.AddRange(old);throw;}
            editor=null;OpenPosts();
        }
    }
    private void Dispatch(string raw)
    {
        string[] pieces=raw.Split('|');
        string cmd=pieces[0];
        string[] a=new string[pieces.Length-1];
        for(int i=0;i<a.Length;i++)a[i]=Encoding.UTF8.GetString(Convert.FromBase64String(pieces[i+1]));
        if(cmd=="pong"){stalledAt=0;return;}
        if(cmd=="cancel"){done=true;return;}
        if(cmd=="broken")throw new InvalidOperationException("\u0418\u043D\u0442\u0435\u0440\u0444\u0435\u0439\u0441: "+a[0]);
        if(cmd=="ready"&&!ready)
        {
            stage="\u043E\u0442\u043E\u0431\u0440\u0430\u0436\u0435\u043D\u0438\u0435 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C";Tree();ready=true;
            Emit("wv",WarmView.Choice().ToString(CultureInfo.InvariantCulture));
            if(controller!=IntPtr.Zero)Check(Method<IntOp>(controller,12)(controller,0));
            return;
        }
        if(!ready)return;
        if(cmd=="wv"){
            string answer=a.Length==1&&WarmView.Choose(a[0])?a[0]:"";
            Emit("wvResult",answer);return;
        }
        if(cmd=="decline"&&(page==Page.Diameter||page==Page.Mcs)){page=Page.Programs;Emit("declined");return;}
        if(cmd=="continue"&&page==Page.Diameter&&a[0]=="diameter"){InspectMcs();return;}
        if(cmd=="continue"&&page==Page.Mcs&&a[0]=="mcs"){OpenPosts();return;}
        if(page==Page.Programs)
        {
            if(cmd=="selected"){ReadSelected();return;}
            if(cmd=="programs"||cmd=="selectedGo"){Programs(cmd=="selectedGo",a);return;}
        }
        if(page==Page.Catalog||page==Page.Output)
        {
            if(cmd=="edit"){OpenEditor(page==Page.Output);return;}
            if(cmd=="editCancel"){editor=null;return;}
            if(cmd=="editSave"){SaveEditor(a);return;}
            if(cmd=="pick"&&editor!=null)
            {
                Require(editRoots?a[0]=="root":(a[0]=="tcl"||a[0]=="def"),"\u041D\u0435\u0438\u0437\u0432\u0435\u0441\u0442\u043D\u043E\u0435 \u043F\u043E\u043B\u0435.");
                string path=Pick(a[0],a[1]);
                Emit("picked",a[0],path,path.Length==0?"":a[0]=="root"?IOPath.GetFileName(path.TrimEnd(new char[]{'\\','/'})):IOPath.GetFileNameWithoutExtension(path),
                    path.Length!=0&&a[0]=="tcl"?PostIniDocument.CompanionDef(path):"");
                return;
            }
        }
        if(page==Page.Catalog)
        {
            if(cmd=="back"){page=Page.Programs;editor=null;Emit("back");return;}
            if(cmd=="reload"){OpenPosts();return;}
            if(cmd=="ini")
            {
                Require(File.Exists(configPath),"\u0424\u0430\u0439\u043B \u043D\u0430\u0441\u0442\u0440\u043E\u0435\u043A \u0435\u0449\u0451 \u043D\u0435 \u0441\u043E\u0437\u0434\u0430\u043D.");
                string exe=IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"notepad.exe");
                var start=new System.Diagnostics.ProcessStartInfo(exe,"\""+configPath+"\"");
                start.UseShellExecute=false;using(var process=System.Diagnostics.Process.Start(start)){}
                Emit("ok");return;
            }
            if(cmd=="posts"){OpenOutput(a);return;}
        }
        if(page==Page.Output)
        {
            if(cmd=="back"){OpenPosts();return;}
            if(cmd=="project"){preferences.Save(Bit(a[0]));Emit("projectSaved");return;}
            if(cmd=="drives"){Media();return;}
            if(cmd=="usb"){ChooseDrive(a[0]);return;}
            if(cmd=="browse")
            {
                string path=Pick("folder",preferences.LastFolder.Length==0?ProjectDirectory:preferences.LastFolder);
                if(path.Length>0)preferences.SaveLastFolder(path);
                Emit("folder",path);return;
            }
            if(cmd=="submit"){ConfirmOutput(a);return;}
        }
        throw new InvalidOperationException("\u0414\u0435\u0439\u0441\u0442\u0432\u0438\u0435 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u0442\u0435\u043A\u0443\u0449\u0435\u043C\u0443 \u0448\u0430\u0433\u0443.");
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FailureKind(IntPtr obj,out int kind);
    private void BrowserProcess(IntPtr args)
    {
        int kind;
        Check(Method<FailureKind>(args,3)(args,out kind));
        // Match the V3 card: an auxiliary or GPU process restart is recoverable.
        if(kind==0||kind==1)Failed(new InvalidOperationException("\u0417\u0430\u0432\u0435\u0440\u0448\u0438\u043B\u0441\u044F \u043F\u0440\u043E\u0446\u0435\u0441\u0441 WebView2 (\u043A\u043E\u0434 "+kind+")."));
        else if(kind==2 && ready && stalledAt==0)
        {
            stalledAt=Environment.TickCount;
            Emit("ping");
        }
    }
    private int stalledAt;
    private static string SharedRoot()
    {
        string root=Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if(String.IsNullOrEmpty(root)||!IOPath.IsPathRooted(root))
            root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(String.IsNullOrWhiteSpace(root))throw new InvalidOperationException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D \u043A\u0430\u0442\u0430\u043B\u043E\u0433 LocalAppData.");
        return root;
    }



    private const string Document = 
        "<!doctype html>\n" +
        "<html lang=\"ru\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">\n" +
        "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; font-src data:; img-src data:; connect-src 'none'; base-uri 'none'; form-action 'none'; object-src 'none'\">\n" +
        "<title>\u041f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u0438\u0440\u043e\u0432\u0430\u043d\u0438\u0435 \u2014 __VERSION__ \u2014 __AUTHOR__</title>\n" +
        "<style>/*\n" +
        "Copyright 2016 The Inter Project Authors (https://github.com/rsms/inter)\n" +
        "\n" +
        "This Font Software is licensed under the SIL Open Font License, Version 1.1.\n" +
        "This license is copied below, and is also available with a FAQ at:\n" +
        "https://openfontlicense.org\n" +
        "\n" +
        "\n" +
        "-----------------------------------------------------------\n" +
        "SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007\n" +
        "-----------------------------------------------------------\n" +
        "\n" +
        "PREAMBLE\n" +
        "The goals of the Open Font License (OFL) are to stimulate worldwide\n" +
        "development of collaborative font projects, to support the font creation\n" +
        "efforts of academic and linguistic communities, and to provide a free and\n" +
        "open framework in which fonts may be shared and improved in partnership\n" +
        "with others.\n" +
        "\n" +
        "The OFL allows the licensed fonts to be used, studied, modified and\n" +
        "redistributed freely as long as they are not sold by themselves. The\n" +
        "fonts, including any derivative works, can be bundled, embedded,\n" +
        "redistributed and/or sold with any software provided that any reserved\n" +
        "names are not used by derivative works. The fonts and derivatives,\n" +
        "however, cannot be released under any other type of license. The\n" +
        "requirement for fonts to remain under this license does not apply\n" +
        "to any document created using the fonts or their derivatives.\n" +
        "\n" +
        "DEFINITIONS\n" +
        "\"Font Software\" refers to the set of files released by the Copyright\n" +
        "Holder(s) under this license and clearly marked as such. This may\n" +
        "include source files, build scripts and documentation.\n" +
        "\n" +
        "\"Reserved Font Name\" refers to any names specified as such after the\n" +
        "copyright statement(s).\n" +
        "\n" +
        "\"Original Version\" refers to the collection of Font Software components as\n" +
        "distributed by the Copyright Holder(s).\n" +
        "\n" +
        "\"Modified Version\" refers to any derivative made by adding to, deleting,\n" +
        "or substituting -- in part or in whole -- any of the components of the\n" +
        "Original Version, by changing formats or by porting the Font Software to a\n" +
        "new environment.\n" +
        "\n" +
        "\"Author\" refers to any designer, engineer, programmer, technical\n" +
        "writer or other person who contributed to the Font Software.\n" +
        "\n" +
        "PERMISSION & CONDITIONS\n" +
        "Permission is hereby granted, free of charge, to any person obtaining\n" +
        "a copy of the Font Software, to use, study, copy, merge, embed, modify,\n" +
        "redistribute, and sell modified and unmodified copies of the Font\n" +
        "Software, subject to the following conditions:\n" +
        "\n" +
        "1) Neither the Font Software nor any of its individual components,\n" +
        "in Original or Modified Versions, may be sold by itself.\n" +
        "\n" +
        "2) Original or Modified Versions of the Font Software may be bundled,\n" +
        "redistributed and/or sold with any software, provided that each copy\n" +
        "contains the above copyright notice and this license. These can be\n" +
        "included either as stand-alone text files, human-readable headers or\n" +
        "in the appropriate machine-readable metadata fields within text or\n" +
        "binary files as long as those fields can be easily viewed by the user.\n" +
        "\n" +
        "3) No Modified Version of the Font Software may use the Reserved Font\n" +
        "Name(s) unless explicit written permission is granted by the corresponding\n" +
        "Copyright Holder. This restriction only applies to the primary font name as\n" +
        "presented to the users.\n" +
        "\n" +
        "4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font\n" +
        "Software shall not be used to promote, endorse or advertise any\n" +
        "Modified Version, except to acknowledge the contribution(s) of the\n" +
        "Copyright Holder(s) and the Author(s) or with their explicit written\n" +
        "permission.\n" +
        "\n" +
        "5) The Font Software, modified or unmodified, in part or in whole,\n" +
        "must be distributed entirely under this license, and must not be\n" +
        "distributed under any other license. The requirement for fonts to\n" +
        "remain under this license does not apply to any document created\n" +
        "using the Font Software.\n" +
        "\n" +
        "TERMINATION\n" +
        "This license becomes null and void if any of the above conditions are\n" +
        "not met.\n" +
        "\n" +
        "DISCLAIMER\n" +
        "THE FONT SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND,\n" +
        "EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO ANY WARRANTIES OF\n" +
        "MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT\n" +
        "OF COPYRIGHT, PATENT, TRADEMARK, OR OTHER RIGHT. IN NO EVENT SHALL THE\n" +
        "COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,\n" +
        "INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, OR CONSEQUENTIAL\n" +
        "DAMAGES, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING\n" +
        "FROM, OUT OF THE USE OR INABILITY TO USE THE FONT SOFTWARE OR FROM\n" +
        "OTHER DEALINGS IN THE FONT SOFTWARE.\n" +
        "*/\n" +
        "@font-face{font-family:\"SB Inter\";font-style:normal;font-weight:100 900;font-display:swap;src:url(\"data:font/woff2;base64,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\") format(\"woff2\");unicode-range:U+0000-00FF,U+0131,U+0152-0153,U+02BB-02BC,U+02C6,U+02DA,U+02DC,U+0304,U+0308,U+2000-206F,U+20AC,U+2122,U+2191,U+2193,U+2212,U+2215,U+FEFF,U+FFFD}\n" +
        "@font-face{font-family:\"SB Inter\";font-style:normal;font-weight:100 900;font-display:swap;src:url(\"data:font/woff2;base64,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\") format(\"woff2\");unicode-range:U+0400-052F,U+1C80-1C8A,U+2116,U+2DE0-2DFF,U+A640-A69F,U+FE2E-FE2F}\n" +
        "/* Light palettes for the whole window, including dialogs and inactive controls. */\n" +
        ":root{\n" +
        " color-scheme:only light;accent-color:var(--accent);\n" +
        " --paper:#fff;--btntext:#fff;--warn:#775726;--warnbg:#fbf5ea;\n" +
        " --ink:#282632;--soft:#605d6d;--muted:#696574;--line:#dfdce5;--fine:#eae8ee;\n" +
        " --bg:#f7f6fa;--bar:#fbfafc;--tint:#f3f1f6;--dock:#eeedf3;--dot:#d8d3e0;\n" +
        " --accent:#70548d;--accent2:#5d4479;--lavline:#bca8d5;--active:#eee7f5;--row:#f8f5fb;\n" +
        " --primary:#46414f;--check:#655274;--inspect-stripe:#a59baa;--inspect-fill:#ece9f2;\n" +
        " --scroll-thumb:#b5afc0;--control-edge:#958d9f;\n" +
        " --shadow:0 27px 76px -32px #39334555,0 5px 18px -9px #37313d35;--ui:-apple-system,BlinkMacSystemFont,\"SB Inter\",\"Segoe UI\",sans-serif;--title-ui:\"Segoe UI\",Inter,system-ui,sans-serif;font:16px/1.42 var(--ui);font-synthesis:none;color:var(--ink);background:var(--bg)\n" +
        "}\n" +
        "\n" +
        ".grip{position:fixed;z-index:4;touch-action:none}.grip.w,.grip.e{top:13px;bottom:13px;width:5px}.grip.n,.grip.s{left:13px;right:13px;height:5px}.grip.w,.grip.nw,.grip.sw{left:0}.grip.e,.grip.ne,.grip.se{right:0}.grip.n,.grip.nw,.grip.ne{top:0}.grip.s,.grip.sw,.grip.se{bottom:0}.grip.nw,.grip.ne,.grip.sw,.grip.se{width:13px;height:13px}.grip.w,.grip.e{cursor:ew-resize}.grip.n,.grip.s{cursor:ns-resize}.grip.nw,.grip.se{cursor:nwse-resize}.grip.sw,.grip.ne{cursor:nesw-resize}\n" +
        "*{box-sizing:border-box}body,html{margin:0;height:100%;overflow:hidden}body{background:var(--bg);user-select:none}\n" +
        "button,input{font:inherit;color:inherit}button{border:0;cursor:default;background:transparent;transition:background .14s,border-color .14s,color .14s}\n" +
        "button:disabled{cursor:default}button:focus-visible,input:focus-visible{outline:2px solid var(--accent);outline-offset:-2px}\n" +
        "[hidden]{display:none!important}svg{width:18px;height:18px;stroke:currentColor;fill:none;stroke-width:1.7;stroke-linecap:round;stroke-linejoin:round;flex:none}h1,h2,p{margin:0}h1,h2{letter-spacing:-.03em}\n" +
        "#shell{height:100%;border-radius:24px;border:1px solid var(--line);overflow:hidden;display:flex;flex-direction:column;min-height:0}\n" +
        "header{display:flex;align-items:center;flex:none;gap:11px;background:var(--bar);padding:0 20px 0 23px;height:60px;border-bottom:1px solid var(--fine)}\n" +
        "header .mark{display:grid;place-items:center;border-radius:10px;background:var(--active);color:var(--accent);width:34px;height:34px}\n" +
        ".mark svg{width:21px;height:21px}.app{font-weight:660;font-size:16px;letter-spacing:-.035em;white-space:nowrap}\n" +
        "#caption{min-width:0;overflow:hidden;text-overflow:ellipsis;font-size:12px;color:var(--soft);white-space:nowrap}\n" +
        "#x{display:grid;place-items:center;border-radius:10px;width:34px;height:34px;margin-left:auto;flex:none;color:var(--soft)}\n" +
        "#x:hover{background:#f7e2e6;color:#a12f42}\n" +
        "#work{padding:21px 23px 0;flex:1;min-height:0;display:flex;flex-direction:column;gap:17px}\n" +
        ".head,.tools,.switchline,.actions,footer,.search,.listtitle,.row,.btn,.set-item,.subbtn{display:flex;align-items:center}\n" +
        ".head{justify-content:space-between;gap:15px;flex:none}\n" +
        "h1{font:650 clamp(24px,2.8vw,31px)/1.18 var(--title-ui);letter-spacing:-.035em}\n" +
        "#lead{font-size:13px;color:var(--soft);line-height:1.5;margin-top:6px}\n" +
        ".search{height:38px;flex:0 1 270px;gap:8px;background:white;border:1px solid var(--line);border-radius:11px;padding:0 12px;color:var(--muted);min-width:145px}\n" +
        ".search:focus-within{border-color:var(--accent);box-shadow:0 0 0 3px var(--active)}\n" +
        ".search input{background:none;min-width:0;flex:1;font-size:13px;color:var(--ink);border:0;outline:none}\n" +
        ".grid{flex:1;min-height:0;display:grid;grid-template-columns:minmax(0,1fr) minmax(295px,34%);gap:16px}\n" +
        ".grid.mcs{grid-template-columns:1fr}.grid.components{grid-template-columns:minmax(195px,30%) minmax(0,1fr)}\n" +
        ".pane{background:white;border:1px solid var(--line);border-radius:17px;overflow:hidden;display:flex;flex-direction:column;min-height:0;box-shadow:0 2px 3px #34303d04}\n" +
        ".listtitle{height:47px;padding:0 16px;gap:9px;background:var(--bar);border-bottom:1px solid var(--fine);flex:none}\n" +
        "h2{font-size:14px;font-weight:630}.tools{gap:6px;margin-left:auto}\n" +
        ".subbtn{gap:4px;font-size:12px;font-weight:520;line-height:1.3;padding:6px 9px;color:var(--accent2);border-radius:8px}\n" +
        ".subbtn:hover,.subbtn:focus-visible{background:var(--active)}\n" +
        ".scroll{overflow:auto;min-height:0;flex:1;overscroll-behavior:contain;scrollbar-color:var(--scroll-thumb) transparent;scrollbar-width:thin}\n" +
        "#tree,#setups{padding:6px}\n" +
        ".row{position:relative;min-height:40px;gap:2px;border:1px solid transparent;border-radius:9px;padding-left:calc(var(--level)*19px + 1px)}\n" +
        ".row:not(.blocked):hover,.set-item:hover{background:var(--row)}\n" +
        ".row.on,.row.on:hover,.set-item.on{background:var(--active);border-color:var(--lavline)}\n" +
        ".row.blocked .pick{color:#97939f}.row.on .pick{color:var(--accent2)}\n" +
        ".row .pick{min-width:0;flex:1;display:flex;align-items:center;gap:10px;padding:9px 11px 9px 1px;text-align:left;font-weight:540;font-size:13px;letter-spacing:-.015em}\n" +
        ".pick .label{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}\n" +
        ".pick .ic{color:var(--accent);flex:none;display:flex}.blocked .ic{color:#aba7b2}\n" +
        ".row .number{margin-left:auto;white-space:nowrap;font-weight:460;font-size:12px;color:var(--soft);font-variant-numeric:tabular-nums}\n" +
        ".row.on .number{color:var(--accent2)}.row.blocked .number{color:inherit}\n" +
        ".tick{width:17px;height:17px;flex:none;border:1.3px solid #a7a2b1;border-radius:5px;display:grid;place-items:center;background:white}\n" +
        ".tick svg{width:14px;height:14px;stroke-width:2.3;opacity:0}\n" +
        ".on .tick{background:var(--accent);border-color:var(--accent);color:white}.on .tick svg{opacity:1}\n" +
        ".blocked .tick{background:#f2f1f5;border-color:var(--line)}.expand{padding:0;width:24px;height:27px;display:grid;place-items:center;color:var(--muted);border-radius:6px}\n" +
        ".expand:hover{background:var(--tint)}.expand svg{width:15px;height:15px;transition:transform .18s}.expand.open svg{transform:rotate(90deg)}\n" +
        ".row.group{background:var(--tint)}.row.group .pick,.row.group .number{font-weight:630;color:var(--ink)}\n" +
        "#componentHint{flex:none;margin:0 16px 12px;border-radius:11px;padding:10px 12px;line-height:1.42;font-size:12px;color:var(--accent2);background:var(--tint)}\n" +
        "@media (max-height:490px),(max-width:710px){#componentHint{padding:5px 7px;margin:0 9px 7px;font-size:11px}}\n" +
        "#options{padding:0 16px}.switchline{cursor:default;justify-content:space-between;gap:8px;padding:15px 0;font-size:13.5px;font-weight:540;line-height:1.35;letter-spacing:-.018em}\n" +
        ".switchline small,.set-item small{display:block;font-size:12px;font-weight:410;line-height:1.4;margin-top:4px;color:var(--muted);letter-spacing:0}\n" +
        ".switchline{padding-block:12px}\n" +
        ".opt+.opt{border-top:1px solid var(--fine)}\n" +
        "input[type=checkbox]{appearance:none;margin:0;flex:none;display:block;width:36px;height:21px;background:#d9d6df;border-radius:14px;position:relative;cursor:default;transition:background .18s}\n" +
        "input[type=checkbox]:checked{background:var(--accent)}\n" +
        "input[type=checkbox]:after{content:\"\";position:absolute;left:3px;top:3px;background:white;box-shadow:0 1px 2px #0002;width:15px;height:15px;border-radius:50%;transition:transform .18s}input[type=checkbox]:checked:after{transform:translateX(15px)}\n" +
        "#format,#mesh{margin:-4px 0 15px;display:grid;gap:7px;font-size:12px}#mesh{color:var(--soft);gap:9px}\n" +
        ".set-item{width:100%;text-align:left;gap:10px;padding:11px 9px;border:1px solid transparent;border-radius:10px}\n" +
        ".set-item span{min-width:0;font-size:13px;font-weight:580;overflow-wrap:anywhere}.set-item i{font:600 12px var(--ui);color:var(--accent)}\n" +
        "#empty{font-size:14px;text-align:center;padding:30px 12px;color:var(--muted)}\n" +
        "footer{flex:none;margin:17px 23px 18px;padding:10px;min-height:62px;gap:12px;background:var(--dock);border:1px solid var(--line);border-radius:16px}\n" +
        ".actions{margin-left:auto;gap:8px}.btn{justify-content:center;gap:8px;min-width:128px;min-height:40px;border:1px solid var(--line);border-radius:11px;padding:8px 16px;font-size:13.5px;font-weight:565;white-space:nowrap;background:#f9f8fa;color:#484350}\n" +
        ".btn:hover{background:white;border-color:#c7bfce}.btn.primary{background:#dfd3ed;border-color:var(--lavline);color:#4b3266}\n" +
        ".btn.primary:hover:not(:disabled){background:#d2bfeb;border-color:#a68fc2}.btn:disabled{opacity:.52}\n" +
        "#stat{display:flex;align-items:center;gap:9px;padding:0 5px;color:var(--soft);font-size:13px;font-weight:525}\n" +
        "#stat svg{color:var(--accent)}#stat.error{color:#9b3344;font-weight:510}\n" +
        "#work:not(.busy){animation:show .19s ease-out}@keyframes show{from{opacity:.6;transform:translateY(4px)}to{opacity:1;transform:translateY(0)}}\n" +
        "@media(max-width:860px){#work{padding:15px 14px 0;gap:12px}.grid{grid-template-columns:minmax(0,1fr) 278px;gap:10px}footer{margin:12px 14px}.btn{min-width:90px}.row{padding-left:calc(var(--level)*13px)}.listtitle{padding:0 10px}.tools{gap:2px}.subbtn{padding:6px}.search{flex-basis:190px}}\n" +
        "@media(max-width:710px){.head{align-items:flex-start}#lead{display:none}h1{font-size:23px}.grid,.grid.components{grid-template-columns:1fr;grid-template-rows:minmax(0,1fr) minmax(115px,40%)}.grid.mcs{grid-template-rows:1fr}.grid.components{grid-template-rows:32% minmax(0,1fr)}.btn{min-width:80px;padding:7px 11px}.tools{flex-wrap:wrap}#stat{font-size:12px}#stat svg{display:none}.app{font-size:14px}header{gap:8px;padding:0 12px;height:52px}#work.compact+footer{margin:12px}.listtitle{height:38px}}\n" +
        "@media(max-height:540px){header{height:48px}#work{padding-top:12px;gap:10px}#lead{display:none}footer{margin-block:10px;min-height:48px;padding:6px}.btn{min-height:34px}.listtitle{height:38px}.switchline{padding:10px 0}}\n" +
        "@media(prefers-reduced-motion:reduce){*{animation:none!important;transition:none!important}}\n" +
        "/* Shared action buttons. Only the two three-action confirmations expand. */\n" +
        "#foot .btn,#x{border:0;box-shadow:none;cursor:default;transition:background-color .16s,color .16s,transform .12s}\n" +
        "#foot .btn{background:rgba(255,255,255,.74);color:#454151}\n" +
        "#work.compact:has(#simple.report)+#foot .btn{padding:9px 17px}\n" +
        "@media(max-width:710px){#work.compact:has(#simple.report)+#foot .btn{padding:8px 12px}}\n" +
        "#foot .btn.primary{color:#52396c;background:#e1d5f0}\n" +
        "#foot .btn:not(:disabled):hover{background:#fff;color:#4d3565}\n" +
        "#foot .btn.primary:not(:disabled):hover{background:#d6c4e9;color:#402a57}\n" +
        "#foot .btn:active:not(:disabled),#x:active{transform:scale(.978)}\n" +
        "#foot .btn:focus-visible,#x:focus-visible{outline:2px solid #8868a5;outline-offset:2px;text-decoration:none}\n" +
        "#foot.equal #stat{display:none}\n" +
        "#work.compact+#foot.equal .actions{display:grid;flex:1;min-width:0;grid-template-columns:repeat(3,minmax(0,1fr));align-items:stretch;gap:8px}\n" +
        "#work.compact+#foot.equal .btn{width:100%;height:100%;min-width:0;padding:8px 6px;white-space:normal;line-height:1.22;font-size:clamp(12px,2.05vw,13.5px);text-wrap:balance}\n" +
        "#x{color:#676674;border-radius:10px}\n" +
        "#x:hover{color:#913656;background:#f7e7ef}\n" +
        "#x svg{width:17px;height:17px;stroke-width:1.85}\n" +
        "@media (prefers-reduced-motion:reduce){#foot .btn,#x{transition:none}}\n" +
        "/* Postprocessing uses the V3 setup panel's typography, palettes, panes and action dock. */\n" +
        "button,input,select{font-family:var(--ui)}\n" +
        ":root{font-variant-numeric:tabular-nums}\n" +
        "button:disabled{opacity:.46}\n" +
        "button:not(:disabled):active{transform:scale(.985)}\n" +
        "#bar{gap:10px;padding-right:15px}.version,.count{font-size:11.5px;font-weight:600;border-radius:7px;padding:3px 7px;color:var(--soft);background:var(--tint);border:1px solid var(--fine);white-space:nowrap}\n" +
        "#caption{font-size:11.5px}#x{margin-left:4px}\n" +
        "#steps{margin-left:auto;display:flex;align-items:center;gap:7px;font-size:12px;color:var(--muted)}\n" +
        "#steps span{display:flex;align-items:center;gap:7px;padding:6px 9px;border-radius:9px;white-space:nowrap;font-weight:520}\n" +
        "#steps span.here{background:var(--active);color:var(--accent2);font-weight:625}\n" +
        "#steps span.past{color:var(--accent)}\n" +
        "#steps svg{width:15px;height:15px}#steps>svg{width:12px;height:12px;color:var(--control-edge)}\n" +
        "#work .head{min-width:0}.titles{min-width:0}#lead{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:100%}\n" +
        "#grid{grid-template-columns:minmax(0,1fr) minmax(313px,34%)}\n" +
        "#grid.enter{animation:arrive .2s cubic-bezier(.2,.72,.22,1)}#grid.prev{--slide:-9px}\n" +
        "@keyframes arrive{from{opacity:0;transform:translateX(var(--slide,9px))}to{opacity:1;transform:none}}\n" +
        ".search{flex-shrink:0}.search>span,.ico,.ic{display:flex;align-items:center;color:var(--accent)}\n" +
        ".pane{min-width:0}.listtitle{height:auto;min-height:47px;gap:8px;flex-wrap:wrap;padding-block:5px}\n" +
        ".listtitle h2{white-space:nowrap}.count{font-size:11px;border:0;padding:2px 7px;background:var(--active);color:var(--accent2)}\n" +
        ".tools{flex-wrap:wrap;gap:3px}.subbtn{min-height:29px;font-weight:535}\n" +
        ".subbtn svg,.btn svg{width:16px;height:16px}\n" +
        "button.icon{display:grid;place-items:center;width:29px;height:29px;padding:0;flex-shrink:0;border-radius:8px;color:var(--soft)}\n" +
        "button.icon svg{width:16px;height:16px}\n" +
        "button.icon:hover:not(:disabled){background:var(--active);color:var(--accent)}\n" +
        ".sep{width:1px;height:16px;background:var(--line);margin-inline:3px}\n" +
        ".scroll,.inner,textarea{scrollbar-width:thin;scrollbar-color:#6552745c transparent}\n" +
        "::-webkit-scrollbar{width:6px;height:6px}::-webkit-scrollbar-thumb{border-radius:8px;background:#6552745c}\n" +
        ".row{padding-right:1px}.row .pick{gap:9px;min-height:39px}\n" +
        ".row .number{font-size:11.5px}.row.on{background:#f0ebf7;border-color:transparent}\n" +
        ".row.on:hover{background:#eae3f4;border-color:transparent}\n" +
        ".row .folderIcon svg{width:17px;height:17px}\n" +
        ".row .pick:disabled{opacity:.56}\n" +
        ".row .tick.part{background:var(--active);border-color:var(--lavline)}\n" +
        ".row .tick.part:before{content:\"\";width:8px;height:2px;border-radius:2px;background:var(--accent)}\n" +
        ".row .tick.part svg{display:none}\n" +
        ".row .tick{margin-inline:1px 2px}.row .expand:disabled{visibility:hidden}\n" +
        ".pane > .bottom{padding:11px 13px;border-top:1px solid var(--fine);display:flex;gap:7px;flex-wrap:wrap}\n" +
        "#options{padding:3px 16px 10px}.switchline{padding-block:15px;gap:13px;font-weight:560}\n" +
        ".opt+.opt{border-top:1px solid var(--fine)}.opt{font-size:13px}\n" +
        ".switchline small{line-height:1.5}.choices{display:flex;flex-direction:column;gap:4px;padding:5px;border-radius:12px;background:var(--bg);margin-bottom:13px;animation:arrive .15s ease-out}\n" +
        ".choices label{font-size:12.5px;display:flex;gap:8px;align-items:center;border-radius:8px;padding:7px 9px;color:var(--soft);transition:background .13s}\n" +
        ".choices label:hover{background:var(--tint)}.choices label:has(:checked){color:var(--accent2);background:white;box-shadow:0 1px 3px #3120400e}\n" +
        ".choices input{margin:0;width:15px;height:15px;accent-color:var(--accent)}.choices small{display:block;color:var(--muted);margin-top:2px}\n" +
        ".block{display:flex;align-items:center;width:100%;gap:10px;border-radius:11px;padding:11px 12px;background:var(--tint);color:var(--accent2);font-size:12.5px;font-weight:555;text-align:left}\n" +
        ".block .label{flex:1;min-width:0;overflow-wrap:anywhere}.block:hover:not(:disabled){background:var(--active)}\n" +
        ".block small{display:block;margin-top:3px;color:var(--soft);font-weight:430;line-height:1.45}\n" +
        "#options>.block,.stack>.block{margin:8px 0 0}.block svg:last-child{width:15px;height:15px}\n" +
        "#stat{min-width:0;line-height:1.4;letter-spacing:-.01em}\n" +
        "#stat span,.cut{min-width:0;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}\n" +
        "#actions{flex:none}.btn{cursor:default;font-weight:570;padding:9px 15px;min-width:114px;min-height:40px}\n" +
        "#foot .btn.primary{min-width:138px}.btn.danger{background:#fbe7ec;color:#973148;border-color:#eec6d0}.btn.danger:hover{background:#f7d9e1}\n" +
        ".none{padding:34px 18px;font-size:13px;line-height:1.55;color:var(--muted);text-align:center}\n" +
        "#posts,.stack{padding:7px}.item{display:flex;align-items:center;gap:12px;min-height:57px;padding:10px 11px;color:var(--ink);font-size:13px;border-radius:10px;text-align:left;width:100%}\n" +
        ".item:hover:not(:disabled){background:var(--row)}.item.on,.item.on:hover{background:var(--active);color:var(--accent2)}\n" +
        ".item .ico{width:34px;height:34px;justify-content:center;border-radius:10px;background:var(--tint)}\n" +
        ".item.on .ico{background:#fff9}.item strong{font-weight:600;display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}\n" +
        ".item small,.tiny{font-size:12px;color:var(--muted);font-weight:430;line-height:1.5;display:block;overflow-wrap:anywhere}\n" +
        ".item small{white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-top:2px}\n" +
        ".grow{flex:1;min-width:0}.item .tail{width:16px;height:16px;color:var(--accent)}\n" +
        ".desc{font-size:12.5px;margin:5px 0 8px;line-height:1.45;color:var(--soft);overflow-wrap:anywhere}\n" +
        ".job{display:flex;align-items:center;gap:10px;margin:0 5px;padding:11px 6px;font-weight:540;font-size:13px}\n" +
        ".job+.job{border-top:1px solid var(--fine)}.job .tiny{font-size:11.5px;overflow-wrap:anywhere;margin-top:3px}\n" +
        ".job svg{color:var(--accent);width:17px;height:17px}\n" +
        ".stationgrid{display:grid;grid-template-columns:repeat(auto-fill,minmax(116px,1fr));gap:10px;padding:14px}\n" +
        ".station{border-radius:13px;border:1px solid var(--fine);display:flex;gap:9px;color:var(--ink);background:var(--bar);height:65px;align-items:center;padding:10px 12px;font-weight:590;font-size:15px;text-align:left}\n" +
        ".station svg{color:var(--accent);width:20px;height:20px}\n" +
        ".station .cut{white-space:normal;display:-webkit-box;-webkit-box-orient:vertical;-webkit-line-clamp:2;overflow-wrap:anywhere}\n" +
        ".station:hover:not(:disabled){border-color:var(--lavline);background:var(--row)}\n" +
        ".station.on,.station.on:hover{background:var(--active);border-color:var(--lavline);color:var(--accent2)}\n" +
        ".station:disabled{opacity:.42;filter:grayscale(.75)}\n" +
        ".wait{display:flex;align-items:center;gap:9px;justify-content:center;padding:15px;color:var(--soft);font-size:13px}\n" +
        ".wait:before{content:\"\";width:14px;height:14px;border:2px solid var(--line);border-top-color:var(--accent);border-radius:50%;animation:spin .85s linear infinite}\n" +
        "@keyframes spin{to{transform:rotate(360deg)}}\n" +
        ".folderline{display:flex;align-items:center;gap:10px;border-top:1px solid var(--fine);padding:11px 14px;font-size:12px;color:var(--muted)}\n" +
        ".folderline>span{flex:1;min-width:0}\n" +
        ".folderline .cut{display:block}.folderline small{display:block;font-weight:600;font-size:12px;color:var(--ink);margin-bottom:2px}\n" +
        ".folderline .btn{font-size:12px;border:0;padding:8px 12px;background:var(--tint);min-height:34px;min-width:0}\n" +
        ".folderline .btn:hover{background:var(--active)}.folderline.on{background:var(--row)}\n" +
        "#chosen{background:var(--bar);border-top:1px solid var(--fine);font-size:12px;padding:11px 15px;display:flex;align-items:center;gap:9px;color:var(--soft);min-height:45px}\n" +
        "#chosen svg{color:var(--accent);width:17px;height:17px}#chosen span{flex:1}\n" +
        "input[type=text],input[type=number],select{border:1px solid var(--line);border-radius:9px;background:#fff;min-width:0;padding:8px 10px;font:450 13px var(--ui);color:var(--ink);outline:none;width:100%}\n" +
        "select{cursor:default;padding-right:5px}\n" +
        "input[type=text]:focus,input[type=number]:focus,select:focus{border-color:var(--lavline);box-shadow:0 0 0 3px var(--active)}\n" +
        ".bin{display:grid;gap:8px;padding:0 0 12px}.bin label{display:flex;align-items:center;gap:10px;font-size:12px}\n" +
        ".bin input{max-width:86px;margin-left:auto}.bin small{font-size:11.5px;line-height:1.5;color:var(--muted)}\n" +
        "dialog{border:1px solid var(--line);background:var(--paper);border-radius:21px;color:var(--ink);padding:0;width:min(526px,calc(100vw - 40px));max-height:calc(100vh - 42px);overflow:hidden;box-shadow:var(--shadow)}\n" +
        "dialog[open]{display:flex;flex-direction:column;animation:pop .18s ease-out}dialog::backdrop{background:#2019322b;backdrop-filter:blur(4px)}\n" +
        "dialog.wide{width:min(734px,calc(100vw - 40px))}\n" +
        "@keyframes pop{from{opacity:0;transform:translateY(7px) scale(.985)}to{opacity:1;transform:none}}\n" +
        ".dhead{display:flex;align-items:center;gap:11px;padding:18px 21px 12px;flex:none}.dhead h2{font:640 21px/1.32 var(--title-ui);letter-spacing:-.025em}\n" +
        ".dhead button{margin-left:auto}.inner{padding:2px 22px 16px;overflow:auto;min-height:0;font-size:13px;line-height:1.52;overflow-wrap:anywhere}\n" +
        ".dfoot{display:flex;align-items:center;gap:8px;justify-content:flex-end;border-top:1px solid var(--fine);padding:13px 20px;background:var(--bar);flex:none}\n" +
        ".dfoot .btn{border:none;background:var(--tint);min-width:100px}.dfoot .btn.primary{background:#e1d5f0}.dfoot .btn.primary:hover{background:#d6c4e9}\n" +
        ".dfoot .btn.danger{background:#f8e2e9;color:#913648}.dfoot .btn.danger:hover{background:#f5cdd9}\n" +
        ".dfoot .subbtn{margin-right:auto}.detail{white-space:pre-wrap;user-select:text;padding:12px 15px;background:var(--bg);border-radius:11px;margin-top:12px;font-size:12.5px;overflow-wrap:anywhere}\n" +
        ".fields{display:grid;grid-template-columns:minmax(0,1fr) minmax(0,48%);gap:14px;padding:10px 0;align-items:center}\n" +
        ".fields+.fields{border-top:1px solid var(--fine)}\n" +
        ".fields strong{font-size:13px;font-weight:570}.num{display:flex;align-items:center;gap:8px;color:var(--soft);margin-left:auto;max-width:145px}\n" +
        ".editgrid{display:grid;grid-template-columns:30% minmax(0,1fr);gap:20px;margin:12px 0}\n" +
        ".editlist{background:var(--bg);border-radius:12px;min-height:160px;padding:5px;max-height:280px;overflow:auto}\n" +
        ".editlist .item{padding:9px;min-height:36px;font-size:12.5px}\n" +
        ".editform label{display:block;font-size:12px;color:var(--soft);font-weight:550;margin:0 0 12px}\n" +
        ".editform label>span{display:flex;align-items:center;gap:6px;margin-top:5px}.editform button{background:var(--tint)}\n" +
        ".sort{display:flex;align-items:center;gap:6px;border-radius:11px;padding:9px 7px;margin-top:6px;background:var(--bg);font-size:13px}.sort .ico{margin-right:7px}\n" +
        ".sort.dragging{opacity:.4}.sort.dragover{box-shadow:inset 0 0 0 2px var(--lavline)}\n" +
        ".sort button:disabled{opacity:.24}.sort .grow{overflow-wrap:anywhere}\n" +
        ".slots{display:flex;gap:6px;flex-wrap:wrap;padding:6px 0}.slots .subbtn{padding:7px 12px;background:var(--tint)}.slots .subbtn:hover{background:var(--active)}\n" +
        "#toast{position:fixed;z-index:10;left:24px;bottom:105px;background:#51465e;color:white;padding:10px 14px;border-radius:12px;font-size:13px;pointer-events:none}\n" +
        "@media(max-width:965px){#caption{display:none}#steps{gap:0}.btn{min-width:91px}#foot .btn.primary{min-width:105px}.app{font-size:15px}}\n" +
        "@media(max-width:860px){#grid{grid-template-columns:minmax(0,1fr) minmax(274px,36%);gap:11px}#steps span{padding:6px}#steps span svg{display:none}#bar{gap:7px}.listtitle{padding-inline:10px}.tools{gap:1px}.subbtn{padding:6px}.search{flex-basis:208px}#work{padding:14px 14px 0;gap:12px}footer{margin:12px 14px}.btn{min-width:80px;padding-inline:12px}#actions{gap:6px}#options{padding-inline:12px}.row{padding-left:calc(var(--level)*13px)}}\n" +
        "@media(max-width:740px){#grid{grid-template-columns:minmax(0,1fr) 258px;grid-template-rows:minmax(0,1fr)}.listtitle{gap:3px}.row .number{font-size:10.5px}#steps{font-size:11px}#steps span{padding:6px 4px}.version{font-size:10px}.search{flex-basis:170px}.folderline{gap:6px;flex-wrap:wrap}.folderline .btn{font-size:11px;padding-inline:6px}.folderline>span{flex-basis:100%}#stat{font-size:12px}#lead{display:none}.head h1{font-size:23px}#bar{padding-inline:13px}}\n" +
        "@media(max-height:560px){.switchline{padding:9px 0}.listtitle{min-height:40px;height:auto}#work{gap:10px;padding-top:11px}.station{height:52px}.job{padding-block:7px}.head h1{font-size:24px}}\n" +
        "@media(prefers-reduced-motion:reduce){*,*::after,*::before{animation:none!important;transition:none!important}}\n" +
        "\n" +
        "#options .switchline{padding-block:11px}\n" +
        "#formats{margin-bottom:9px}\n" +
        "#outputActions{display:grid;gap:8px;padding-top:11px}\n" +
        "#tree .row.on+.row.on{margin-top:1px}\n" +
        "@media(max-height:560px){#options .switchline{padding-block:9px}}\n" +
        "#wv-options,#wv-dismiss,#wv-apply{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;justify-content:center;font:600 14px/1.2 Inter,\"Segoe UI\",sans-serif;user-select:none;text-align:center;cursor:default}\n" +
        "#wv-options,#wv-dismiss{flex:0 0 auto;width:32px;height:32px;border-radius:10px;color:#575363}\n" +
        "#wv-options{margin-left:auto}#wv-options+.round,#wv-options+#x{margin-left:0}\n" +
        "#wv-options svg,#wv-dismiss svg{display:block;width:19px;height:19px;fill:none;stroke:currentColor;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round}\n" +
        "#wv-options:hover{background:#ece8f3;color:#614282}#wv-dismiss:hover{color:#a53949;background:#f8e8eb}\n" +
        "dialog#wv-dialog{position:fixed;inset:0;display:none;margin:auto;padding:0;box-sizing:border-box;width:min(464px,calc(100vw - 24px));height:auto;max-height:calc(100vh - 22px);max-width:none;min-width:0;min-height:0;overflow:auto;overscroll-behavior:contain;background:#fcfbfe;color:#292635;border:1px solid #ded9e6;border-radius:20px;text-align:left;font:14px/1.45 Inter,\"Segoe UI\",sans-serif;box-shadow:0 12px 42px #2b1c451c;user-select:none}\n" +
        "dialog#wv-dialog[open]{display:block;animation:none;height:fit-content}\n" +
        "dialog#wv-dialog::backdrop{background:rgba(42,33,58,.18);backdrop-filter:blur(4px)}\n" +
        "#wv-dialog .wv-top{display:flex;align-items:center;gap:8px;justify-content:space-between;color:#716c7e;padding:9px 14px 9px 21px;border-bottom:1px solid #eae7ee;font:500 12px/1.25 Inter,\"Segoe UI\",sans-serif}\n" +
        "#wv-dialog .wv-top span{min-width:0;text-overflow:ellipsis;white-space:nowrap;overflow:hidden}\n" +
        "#wv-dialog .wv-body{padding:18px 21px 19px}\n" +
        "#wv-dialog h2{font:650 21px/1.23 Inter,\"Segoe UI\",sans-serif;letter-spacing:-.03em;margin:0 0 7px;color:#292635}\n" +
        "#wv-dialog #wv-note,#wv-inline p,#wv-dialog #wv-alert{font:400 13px/1.47 Inter,\"Segoe UI\",sans-serif;letter-spacing:0;margin:0;color:#635e70}\n" +
        "#wv-dialog .wv-line,#wv-inline .wv-line{box-sizing:border-box;display:flex;align-items:flex-start;gap:11px;font:500 14px/1.35 Inter,\"Segoe UI\",sans-serif;letter-spacing:0;margin:16px 0 0;padding:13px 12px;border:1px solid #e3dfec;border-radius:13px;background:white;color:#2c2937;cursor:default;text-transform:none}\n" +
        "#wv-dialog .wv-line input,#wv-inline .wv-line input{all:unset;box-sizing:border-box;appearance:none;display:grid;place-items:center;flex:none;width:18px;height:18px;border:1.4px solid #bdb7c9;border-radius:5px;background:#fff;opacity:1;position:static;margin:1px 0 0}\n" +
        "#wv-dialog .wv-line input:checked,#wv-inline .wv-line input:checked{border-color:var(--accent,#71568f);background:var(--accent,#71568f)}\n" +
        "#wv-dialog .wv-line,#wv-inline .wv-line{display:grid;grid-template-columns:18px 1fr}\n" +
        "#wv-dialog .wv-line input,#wv-inline .wv-line input,#wv-dialog .wv-tick,#wv-inline .wv-tick{grid-column:1;grid-row:1}\n" +
        "#wv-dialog .wv-line input::after,#wv-inline .wv-line input::after,#wv-dialog .wv-line input::before,#wv-inline .wv-line input::before{display:none!important}\n" +
        "#wv-dialog .wv-tick,#wv-inline .wv-tick{display:none;width:18px;height:18px;pointer-events:none;stroke:white;fill:none;stroke-linecap:round;stroke-linejoin:round;stroke-width:2;margin-top:1px;z-index:1}\n" +
        "#wv-dialog input:checked+.wv-tick,#wv-inline input:checked+.wv-tick{display:block}\n" +
        "#wv-options[hidden]{display:none}\n" +
        "#wv-dialog .wv-line strong,#wv-inline .wv-line strong{font:600 14px/1.35 Inter,\"Segoe UI\",sans-serif;letter-spacing:-.01em}\n" +
        "#wv-dialog .wv-line small,#wv-inline .wv-line small{display:block;color:#746e81;font:400 12px/1.45 Inter,\"Segoe UI\",sans-serif;margin-top:3px}\n" +
        "#wv-dialog .wv-actions{display:flex;justify-content:flex-end;margin-top:16px}\n" +
        "#wv-dialog #wv-apply{min-height:37px;min-width:122px;padding:8px 17px;border-radius:11px;background:var(--accent,#71568f);color:white}\n" +
        "#wv-dialog #wv-apply:hover{filter:brightness(.93)}\n" +
        "#wv-dialog :disabled{opacity:.6}\n" +
        "#wv-dialog #wv-alert{margin-top:9px;color:#a33649}\n" +
        "#wv-options:focus-visible,#wv-dialog :focus-visible,#wv-inline .wv-line input:focus-visible{outline:2px solid #8370a5;outline-offset:3px}\n" +
        "#wv-inline p{margin-top:6px;font-size:12px}\n" +
        "@media(max-height:540px){\n" +
        " #appearance .dialogbar{padding:7px 12px;min-height:40px}\n" +
        " #appearance .dialoginner{overflow-y:auto;min-height:0}\n" +
        " #appearance .folderline + p{margin:4px 0 6px;font-size:11px;line-height:1.24}\n" +
        " #appearance #wv-inline .wv-line strong{font-size:12px}\n" +
        " #appearance .dialoginner .accentline{min-height:32px}\n" +
        "}\n" +
        "@media(max-height:540px){#appearance .dialoginner{padding:10px 14px 14px}#appearance .dialoginner h2{font-size:18px;margin-bottom:9px}#appearance .dialoginner h3{font-size:13px;margin-block:9px 5px}#appearance .dialoginner #accentHeading{padding-top:8px;margin-top:8px}#appearance #wv-inline .wv-line{margin-top:8px;padding:8px 10px}#appearance #wv-inline p{font-size:11px;line-height:1.32}}\n" +
        "@media(max-height:350px),(max-width:390px){\n" +
        " #wv-dialog .wv-top{padding:4px 10px 4px 14px}#wv-dialog .wv-body{padding:10px 14px 12px}#wv-dialog h2{font-size:17px;margin-bottom:4px}#wv-dialog #wv-note{font-size:12px;line-height:1.34}#wv-dialog .wv-line{padding:8px 10px;margin-top:9px}#wv-dialog .wv-actions{margin-top:9px}#wv-dialog #wv-apply{min-height:31px}\n" +
        "}\n" +
        "@media(max-height:276px){\n" +
        " dialog#wv-dialog{max-height:calc(100vh - 10px);width:min(450px,calc(100vw - 14px));border-radius:14px}\n" +
        " #wv-dialog .wv-body{padding:7px 12px 9px}#wv-dialog .wv-top{padding:2px 10px 2px 12px}\n" +
        " #wv-dialog .wv-line{padding:7px 9px;gap:8px;margin-top:7px}#wv-dialog .wv-line strong{font-size:12.5px;line-height:1.25}\n" +
        " #wv-dialog .wv-line small{font-size:11px;line-height:1.2;margin-top:2px}#wv-dialog h2{font-size:16px}\n" +
        " #wv-dialog #wv-note{line-height:1.3;font-size:11.5px}#wv-dialog .wv-actions{margin-top:7px}\n" +
        "}\n" +
        "/* Keep secondary buttons distinct on the tinted footer of a dialog. */\n" +
        ".dfoot .btn{transition:background-color .15s,color .15s,transform .12s}\n" +
        ".dfoot .btn:not(.primary):not(.danger):not(:disabled):hover{background:#e4daef;color:#4c3466}\n" +
        ".dfoot .btn:not(.primary):not(.danger):not(:disabled):active{background:#d7c8e7}\n" +
        "#bar #wv-options{margin-left:0}\n" +
        "dialog.mcs-view{width:min(772px,calc(100vw - 40px))}\n" +
        ".mcs-view .dhead{padding-bottom:14px}\n" +
        ".mcs-view .dhead .ico{color:var(--warn)}\n" +
        ".mcs-view .inner{padding:0 22px 18px;scrollbar-gutter:stable}\n" +
        ".mcs-bar,.mcs-bar label,.mcs-program,.mcs-program span,.mcs-counts,.mcs-chip,.mcs-table td:last-child span{display:flex;align-items:center;gap:8px}\n" +
        ".mcs-bar{flex:none;justify-content:space-between;padding:10px 22px;background:var(--bg);border-block:1px solid var(--fine);font-size:14px}\n" +
        ".mcs-bar strong{font-weight:610}.mcs-bar label{font-size:12.5px;font-weight:530;color:var(--soft);gap:10px}\n" +
        ".mcs-section{user-select:text;padding-top:15px}\n" +
        ".mcs-section+.mcs-section{border-top:1px solid var(--line);margin-top:18px}\n" +
        ".mcs-program{gap:14px;flex-wrap:wrap;row-gap:5px}\n" +
        ".mcs-program h3{font:650 16px/1.35 var(--ui);margin:0;color:var(--ink)}\n" +
        ".mcs-program span{min-width:0;gap:6px;color:var(--muted);font-size:12.5px}\n" +
        ".mcs-program svg{width:16px;height:16px;color:var(--accent)}\n" +
        ".mcs-counts{flex-wrap:wrap;margin:10px 0 12px}\n" +
        ".mcs-chip{font-size:12.5px;font-weight:600;border-radius:9px;padding:5px 9px;background:var(--active);color:var(--accent2)}\n" +
        ".mcs-chip b{font-weight:510;white-space:nowrap;font-size:12px;border-left:1px solid #6f598338;padding-left:8px}\n" +
        ".mcs-chip.diff{background:#f9ecda;color:#855017}\n" +
        ".mcs-note,.mcs-error{padding:8px 11px;margin:9px 0;border-radius:9px;font-size:12.5px}\n" +
        ".mcs-note{background:var(--warnbg);color:var(--warn)}\n" +
        ".mcs-table{border:1px solid var(--fine);border-spacing:0;table-layout:fixed;width:100%;font-size:12.5px;line-height:1.4;border-radius:12px}\n" +
        ".mcs-table th,.mcs-table td{text-align:left;padding:9px 10px;overflow-wrap:anywhere;vertical-align:top}\n" +
        ".mcs-table th{position:sticky;top:0;background:var(--bg);color:var(--muted);font-size:12px;font-weight:560}\n" +
        ".mcs-table tr:first-child th:first-child{border-top-left-radius:11px}.mcs-table tr:first-child th:last-child{border-top-right-radius:11px}\n" +
        ".mcs-table tr:last-child td:first-child{border-bottom-left-radius:11px}.mcs-table tr:last-child td:last-child{border-bottom-right-radius:11px}\n" +
        ".mcs-table td{border-top:1px solid var(--fine)}\n" +
        ".mcs-table :is(th,td):first-child{text-align:center;color:var(--muted);padding-inline:3px}\n" +
        ".mcs-table td:last-child{color:var(--muted);font-size:12px}\n" +
        ".mcs-table td:last-child span{gap:5px;align-items:flex-start}.mcs-table td svg{width:15px;height:15px;margin-top:1px}\n" +
        ".mcs-table .diff{background:#fffbf3}\n" +
        ".mcs-table .diff td:nth-child(n+3){color:#855017;font-weight:570}\n" +
        ".mcs-chip.unknown,.mcs-error,.mcs-table .unknown{background:#fceef1;color:#8c3147}\n" +
        ".mcs-table .unknown td:last-child{color:#8c3147;font-weight:590}\n" +
        ".mcs-table :is(.unknown,.diff) td:nth-child(2){font-weight:600}\n" +
        ".mcs-table td small{display:block;font-size:12px;font-weight:430;margin-top:3px}\n" +
        "@media(max-width:820px){#bar{gap:5px}#bar #wv-options{width:27px}#steps span{padding-inline:4px}.mcs-table th,.mcs-table td{padding:8px}}\n" +
        "@media(max-width:705px){#bar{gap:4px}#steps>svg{display:none}#steps{font-size:10.5px}}\n" +
        "@media(max-height:530px){.mcs-view .dhead{padding-block:11px}.mcs-view .dfoot{padding-block:10px}.mcs-bar{padding-block:8px}}\n" +
        "\n" +
        "</style></head>\n" +
        "<body>\n" +
        "<div id=\"shell\">\n" +
        "<header id=\"bar\"><div class=\"mark\" data-icon=\"layers\"></div><span class=\"app\">\u041f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u0438\u0440\u043e\u0432\u0430\u043d\u0438\u0435</span><span class=\"version\">__VERSION__</span><span id=\"caption\">__AUTHOR__</span>\n" +
        "<nav id=\"steps\" aria-label=\"\u042d\u0442\u0430\u043f\u044b\"></nav>\n" +
        "<button id=\"x\" title=\"\u0417\u0430\u043a\u0440\u044b\u0442\u044c (Esc)\" aria-label=\"\u0417\u0430\u043a\u0440\u044b\u0442\u044c\" data-do=\"cancel\" data-icon=\"close\"></button></header>\n" +
        "<main id=\"work\">\n" +
        "<div class=\"head\"><div class=\"titles\"><h1 id=\"heading\">\u041f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u044b \u0434\u043b\u044f \u0432\u044b\u0432\u043e\u0434\u0430</h1><p id=\"lead\">\u0427\u0442\u0435\u043d\u0438\u0435 \u0434\u0435\u0440\u0435\u0432\u0430 NX\u2026</p></div>\n" +
        "<label class=\"search\"><span data-icon=\"search\"></span><input id=\"query\" type=\"search\" placeholder=\"\u041d\u0430\u0439\u0442\u0438 \u043f\u0430\u043f\u043a\u0443\" aria-label=\"\u041f\u043e\u0438\u0441\u043a\" autocomplete=\"off\" spellcheck=\"false\"></label></div>\n" +
        "<div class=\"grid\" id=\"grid\"></div>\n" +
        "</main>\n" +
        "<footer id=\"foot\"><div id=\"stat\" role=\"status\"></div><div class=\"actions\" id=\"actions\"></div></footer>\n" +
        "</div>\n" +
        "<dialog id=\"modal\" aria-labelledby=\"dialogTitle\"></dialog>\n" +
        "<dialog id=\"alert\" aria-labelledby=\"alertTitle\"></dialog>\n" +
        "<div id=\"toast\" role=\"status\" hidden></div>\n" +
        "<script>const paths={\n" +
        " layers:'M12 3 2.5 8 12 13 21.5 8 12 3ZM2.5 12 12 17 21.5 12M2.5 16 12 21 21.5 16',\n" +
        " close:'M6 6 18 18M6 18 18 6',search:'M18 10.5a7.5 7.5 0 1 0-15 0 7.5 7.5 0 1 0 15 0M16 16l5 5',\n" +
        " check:'M5 12l4.5 4.5L19 7',arrow:'M9 5l7 7-7 7',folder:'M2.5 7V5.5Q2.5 4 4 4h6l2.3 2.4H20q1.5 0 1.5 1.5v10.6Q21.5 20 20 20H4q-1.5 0-1.5-1.5V7ZM3 10h18',\n" +
        " axes:'M12 3v10l-8 5M12 13l8 5M9 6l3-3 3 3M5 14l-1 4 4 1M19 14l1 4-4 1',\n" +
        " box:'M12 2 3 7v10l9 5 9-5V7l-9-5Zm0 20V12l9-5M3 7l9 5'\n" +
        "};\n" +
        "const svg=name=>'<svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"'+paths[name]+'\"/></svg>';\n" +
        "\n" +
        "Object.assign(paths,{\n" +
        " next:'M4 12h16m-6-6 6 6-6 6',back:'M20 12H4m6-6-6 6 6 6',\n" +
        " file:'M6 2.5h8l5 5V21H5V2.5h1M14 3v5h5M8 12h8m-8 4h6',\n" +
        " code:'M8 6 2 12l6 6m8-12 6 6-6 6M14 3l-4 18',\n" +
        " mill:'M4 3h16v18H4zM4 16h16M8 3v8h8V3M12 11v3m4 4.5h1',\n" +
        " refresh:'M20 5v5h-5M4 19v-5h5M5 9a7.6 7.6 0 0 1 14-1l1 2M4 14l1 2a7.6 7.6 0 0 0 14-1',\n" +
        " expand:'M6 9l6-6 6 6M6 15l6 6 6-6',fold:'M6 3l6 6 6-6M6 21l6-6 6 6',\n" +
        " split:'M4 3v12a3 3 0 0 0 3 3h13M4 12a5 5 0 0 1 5-5h11m-3-3 3 3-3 3m0 5 3 3-3 3',\n" +
        " usb:'M8 9V3h8v6M6 9h12v9a3 3 0 0 1-3 3H9a3 3 0 0 1-3-3V9ZM11 6v1m2-1v1m-3 9h4',\n" +
        " select:'M4 5V3h4m8 0h5v4m0 8v5h-4M4 15v5h4M8 7l10 5-4 1 2 4-2 1-2-4-3 3Z',\n" +
        " warn:'M10.3 4a2 2 0 0 1 3.4 0l8 14a2 2 0 0 1-1.7 3H4a2 2 0 0 1-1.7-3ZM12 9v4m0 3v.5',\n" +
        " up:'M6 15l6-6 6 6',down:'M6 9l6 6 6-6',first:'M6 17l6-6 6 6M6 6h12',last:'M6 7l6 6 6-6M6 18h12',\n" +
        " drag:'M9 6v.1m6-.1v.1M9 12v.1m6-.1v.1M9 18v.1m6-.1v.1',plus:'M12 4v16M4 12h16',\n" +
        " sliders:'M3 7h6m4 0h8M3 17h10m4 0h4M9 5h4v4H9zm4 10h4v4h-4z',\n" +
        " chain:'M10 13a4 4 0 0 0 6 0l4-4a4 4 0 0 0-6-6l-2 2M14 11a4 4 0 0 0-6 0l-4 4a4 4 0 0 0 6 6l2-2',\n" +
        " edit:'M4 16 16 4l4 4L8 20l-5 1zm10-10 4 4',info:'M21 12a9 9 0 1 0-18 0 9 9 0 1 0 18 0M12 11v5m0-9v.3'\n" +
        "});\n" +
        "const $=id=>document.getElementById(id),all=(s,p=document)=>Array.from(p.querySelectorAll(s));\n" +
        "const esc=s=>String(s??'').replace(/[&<>\"']/g,ch=>({'&':'&amp;','<':'&lt;','>':'&gt;','\"':'&quot;',\"'\":'&#39;'}[ch]));\n" +
        "const enc=new TextEncoder(),dec=new TextDecoder(),port=window.chrome.webview;\n" +
        "function b64(s){let t='',buf=enc.encode(String(s));for(let i=0;i<buf.length;i+=16384)t+=String.fromCharCode(...buf.subarray(i,i+16384));return btoa(t)}\n" +
        "function send(cmd,...args){port.postMessage([cmd,...args.map(b64)].join('|'))}\n" +
        "function unpack(raw){return dec.decode(Uint8Array.from(atob(raw),c=>c.charCodeAt(0)))}\n" +
        "const rows=(a,n)=>Array.from({length:a.length/n},(_,i)=>a.slice(i*n,(i+1)*n));\n" +
        "const bit=b=>b?'1':'0',checked=b=>b?' checked':'',disabled=b=>b?' disabled':'';\n" +
        "const btn=(cmd,label,ico='',cls='subbtn',off=false,tip='')=>'<button type=\"button\" class=\"'+cls+'\" data-do=\"'+cmd+'\"'+disabled(off)+(tip?' title=\"'+esc(tip)+'\" aria-label=\"'+esc(tip)+'\"':'')+'>'+(ico?svg(ico):'')+esc(label)+'</button>';\n" +
        "const icon=(cmd,name,tip,off=false)=>btn(cmd,'',name,'icon',off,tip);\n" +
        "const action=(cmd,label,ico='',off=false)=>btn(cmd,label,ico,'btn primary',off);\n" +
        "const block=(cmd,ico,label,desc='',off=false)=>'<button type=\"button\" class=\"block\" data-do=\"'+cmd+'\"'+disabled(off)+'>'+svg(ico)+'<span class=\"label\">'+esc(label)+(desc?'<small>'+esc(desc)+'</small>':'')+'</span>'+svg('arrow')+'</button>';\n" +
        "const toggle=(id,label,desc,on=false)=>'<label class=\"switchline\"><span>'+esc(label)+(desc?'<small>'+esc(desc)+'</small>':'')+'</span><input id=\"'+id+'\" type=\"checkbox\"'+checked(on)+'></label>';\n" +
        "const pane=(title,count,tools,body)=>'<section class=\"pane\"><div class=\"listtitle\"><h2>'+esc(title)+'</h2>'+(count!==null?'<span class=\"count\">'+esc(count)+'</span>':'')+(tools?'<div class=\"tools\">'+tools+'</div>':'')+'</div>'+body+'</section>';\n" +
        "const hint=t=>'<div class=\"none\">'+esc(t)+'</div>';\n" +
        "const lower=s=>s.toLocaleLowerCase('ru-RU'),query=()=>lower($('query').value.trim());\n" +
        "let step=0,pending=false,modal='',gate='',nodes=[],programIds=new Set(),folded=new Set(),jobs=[],posts=[],postMap=[],pick=-1,opMode=[],editor=[],edited=0,editKind='',moves=[],dragged=-1;\n" +
        "let prefs={num:false,desc:false,full:false,z:false},out={},targets=[],ongoing=false,warn='',selected=null;\n" +
        "const show=(id,b)=>$(id).hidden=!b;\n" +
        "function status(t,ico='layers'){ $('stat').innerHTML=svg(ico)+'<span title=\"'+esc(t)+'\">'+esc(t)+'</span>' }\n" +
        "function request(cmd,...a){if(pending)return;pending=true;send(cmd,...a)}\n" +
        "function fail(e){const text=String(e.stack||e.message||e);send('broken',text.slice(0,3000))}\n" +
        "window.addEventListener('error',e=>fail(e.error||e.message));window.addEventListener('unhandledrejection',e=>fail(e.reason));\n" +
        "all('[data-icon]').forEach(n=>n.innerHTML=svg(n.dataset.icon));\n" +
        "function dialog(kind,title,body,buttons='',wide=false,mark='layers'){\n" +
        " const d=$('modal');modal=kind;\n" +
        " d.className=wide?'wide':'';\n" +
        " d.innerHTML='<div class=\"dhead\"><span class=\"ico\">'+svg(mark)+'</span><h2 id=\"dialogTitle\">'+esc(title)+'</h2>'+icon('dismiss','close','\u0417\u0430\u043a\u0440\u044b\u0442\u044c')+'</div><div class=\"inner\">'+body+'</div><div class=\"dfoot\">'+(buttons||btn('dismiss','\u0417\u0430\u043a\u0440\u044b\u0442\u044c','','btn'))+'</div>';\n" +
        " if(!d.open)d.showModal();\n" +
        "}\n" +
        "function notice(text,title='\u041f\u0440\u043e\u0432\u0435\u0440\u044c\u0442\u0435 \u043f\u0430\u0440\u0430\u043c\u0435\u0442\u0440\u044b'){\n" +
        " const d=$('alert');\n" +
        " d.innerHTML='<div class=\"dhead\"><span class=\"ico\">'+svg('warn')+'</span><h2 id=\"alertTitle\">'+esc(title)+'</h2></div><div class=\"inner\"><div style=\"white-space:pre-wrap;user-select:text\">'+esc(text)+'</div></div><div class=\"dfoot\">'+action('ack','\u041f\u043e\u043d\u044f\u0442\u043d\u043e')+'</div>';\n" +
        " if(!d.open)d.showModal()\n" +
        "}\n" +
        "function dismiss(signal=true){\n" +
        " if(signal&&modal==='gate')send('decline');\n" +
        " if(signal&&modal==='editor')send('editCancel');\n" +
        " if($('modal').open)$('modal').close();\n" +
        " modal='';gate='';\n" +
        "}\n" +
        "$('modal').oncancel=e=>{e.preventDefault();if(!pending)dismiss()};\n" +
        "function page(next,heading,lead,placeholder,body,buttons){\n" +
        " let prev=step>next;step=next;\n" +
        " $('heading').textContent=heading;$('lead').textContent=lead;$('lead').title=lead;\n" +
        " $('query').value='';$('query').placeholder=placeholder;\n" +
        " $('steps').innerHTML=['\u041f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u044b','\u041f\u043e\u0441\u0442\u044b','\u0412\u044b\u0432\u043e\u0434'].map((s,i)=>'<span class=\"'+(step===i?'here':step>i?'past':'')+'\" '+(step===i?'aria-current=\"step\"':'')+'>'+svg(step>i?'check':['folder','code','mill'][i])+s+'</span>').join(svg('arrow'));\n" +
        " $('grid').className='grid';$('grid').innerHTML=body;\n" +
        " void $('grid').offsetWidth;$('grid').className='grid enter'+(prev?' prev':'');\n" +
        " $('actions').innerHTML=(next?btn('back','\u041d\u0430\u0437\u0430\u0434','back','btn'):'')+btn('cancel','\u041e\u0442\u043c\u0435\u043d\u0430','','btn')+buttons;\n" +
        "}\n" +
        "function showPrograms(){\n" +
        " let prep='<div id=\"options\" class=\"scroll\"><div class=\"opt\">'+toggle('num','\u041d\u0443\u043c\u0435\u0440\u043e\u0432\u0430\u0442\u044c \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u0438','\u0412 \u043f\u043e\u0440\u044f\u0434\u043a\u0435 \u0434\u0435\u0440\u0435\u0432\u0430 Program Order',prefs.num)+'</div>'+\n" +
        " '<div class=\"opt\">'+toggle('desc','\u041e\u043f\u0438\u0441\u0430\u043d\u0438\u0435 \u0438\u043d\u0441\u0442\u0440\u0443\u043c\u0435\u043d\u0442\u0430','\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u043f\u0430\u0440\u0430\u043c\u0435\u0442\u0440\u044b \u0432 Description',prefs.desc)+\n" +
        " '<div id=\"formats\" class=\"choices\"'+(prefs.desc?'':' hidden')+'><label><input type=\"radio\" name=\"format\" value=\"d\"'+checked(!prefs.full)+'><span>\u0422\u043e\u043b\u044c\u043a\u043e \u0434\u0438\u0430\u043c\u0435\u0442\u0440<small>\u23006</small></span></label><label><input type=\"radio\" name=\"format\" value=\"full\"'+checked(prefs.full)+'><span>\u0414\u0438\u0430\u043c\u0435\u0442\u0440 \u0438 \u043f\u0430\u0440\u0430\u043c\u0435\u0442\u0440\u044b T, H, D<small>\u23006_T2_H3_D4</small></span></label></div></div>'+\n" +
        " '<div class=\"opt\">'+toggle('z','\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c Zmin','\u0412 \u0438\u043c\u0435\u043d\u0430 \u0432\u044b\u0434\u0435\u043b\u0435\u043d\u043d\u044b\u0445 \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u0439 \u0438\u043b\u0438 \u0432\u0441\u0435\u0445, \u0435\u0441\u043b\u0438 \u0432 NX \u043d\u0435\u0442 \u0432\u044b\u0434\u0435\u043b\u0435\u043d\u0438\u044f',prefs.z)+'</div>'+\n" +
        " '<div class=\"opt\" style=\"padding-top:5px\">'+block('selected','select','\u0412\u044b\u0431\u0440\u0430\u043d\u043d\u044b\u0435 \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u0438','\u0422\u043e\u043b\u044c\u043a\u043e \u0432\u044b\u0434\u0435\u043b\u0435\u043d\u043d\u044b\u0435 \u0432 \u043d\u0430\u0432\u0438\u0433\u0430\u0442\u043e\u0440\u0435 NX')+'</div></div>';\n" +
        " let tools=btn('all','\u0412\u0441\u0435')+btn('none','\u0421\u043d\u044f\u0442\u044c \u0432\u0441\u0435')+'<i class=\"sep\"></i>'+icon('expand','expand','\u0420\u0430\u0437\u0432\u0435\u0440\u043d\u0443\u0442\u044c \u0432\u0441\u0451')+icon('fold','fold','\u0421\u0432\u0435\u0440\u043d\u0443\u0442\u044c \u0432\u0441\u0451');\n" +
        " page(0,'\u041f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u044b \u0434\u043b\u044f \u0432\u044b\u0432\u043e\u0434\u0430','\u041e\u0442\u043c\u0435\u0442\u044c\u0442\u0435 \u043f\u0430\u043f\u043a\u0438 \u0441 \u0423\u041f. \u0412\u044b\u0431\u043e\u0440 \u043e\u0431\u0449\u0435\u0439 \u043f\u0430\u043f\u043a\u0438 \u0432\u043a\u043b\u044e\u0447\u0430\u0435\u0442 \u0432\u0441\u044e \u0432\u0435\u0442\u043a\u0443.','\u041d\u0430\u0439\u0442\u0438 \u043f\u0430\u043f\u043a\u0443',\n" +
        " pane('Program Order',nodes.filter(n=>n.count).length,tools,'<div id=\"tree\" class=\"scroll\"></div>')+pane('\u041f\u043e\u0434\u0433\u043e\u0442\u043e\u0432\u043a\u0430',null,'',prep),action('advance','\u0414\u0430\u043b\u0435\u0435','next',true));\n" +
        " drawTree()\n" +
        "}\n" +
        "function drawTree(focus){\n" +
        " const q=query(),visible=new Set(),matches=new Set(),counts=new Array(nodes.length).fill(0),totals=counts.slice();\n" +
        " for(let i=nodes.length-1;i>=0;i--){\n" +
        "   const n=nodes[i];if(n.count)totals[i]++;if(programIds.has(i))counts[i]++;\n" +
        "   if(q&&lower(n.path+' '+n.name).includes(q))matches.add(i);\n" +
        "   if(n.parent>=0){totals[n.parent]+=totals[i];counts[n.parent]+=counts[i];if(matches.has(i))matches.add(n.parent)}\n" +
        " }\n" +
        " const s=[];let hiddenUntil=-1;\n" +
        " nodes.forEach((n,i)=>{\n" +
        "   if(q?!matches.has(i):i<hiddenUntil)return;\n" +
        "   const sub=n.end>i+1,open=q||!folded.has(i);\n" +
        "   if(sub&&!open)hiddenUntil=n.end;\n" +
        "   const on=n.count?programIds.has(i):!!totals[i]&&counts[i]===totals[i],partial=!n.count&&counts[i]>0&&!on;\n" +
        "   const detail=n.count?n.count+' \u043e\u043f.':totals[i]?totals[i]+' \u0423\u041f':'';\n" +
        "   s.push('<div class=\"row'+(!n.ok?' blocked':'')+(on?' on':'')+'\" style=\"--level:'+n.level+'\">'+\n" +
        "    '<button class=\"expand'+(open?' open':'')+'\" data-do=\"fold:'+i+'\" aria-label=\"'+(open?'\u0421\u0432\u0435\u0440\u043d\u0443\u0442\u044c':'\u0420\u0430\u0437\u0432\u0435\u0440\u043d\u0443\u0442\u044c')+'\" aria-expanded=\"'+!!open+'\"'+disabled(!sub||!!q)+'>'+svg('arrow')+'</button>'+\n" +
        "    '<button class=\"pick\" role=\"checkbox\" aria-checked=\"'+(partial?'mixed':!!on)+'\" data-do=\"node:'+i+'\" title=\"'+esc(n.path)+'\"'+disabled(!n.ok)+'><span class=\"tick'+(partial?' part':'')+'\">'+svg('check')+'</span><span class=\"ic folderIcon\">'+svg(n.count?'file':'folder')+'</span><span class=\"label\">'+esc(n.name)+'</span><span class=\"number\">'+detail+'</span></button></div>');\n" +
        " });\n" +
        " $('tree').innerHTML=s.join('')||hint(q?'\u041f\u0430\u043f\u043a\u0430 \u043d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d\u0430':'\u0412 \u043f\u0440\u043e\u0435\u043a\u0442\u0435 \u043d\u0435\u0442 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u043d\u044b\u0445 \u043f\u0430\u043f\u043e\u043a.');\n" +
        " if(focus)document.querySelector('[data-do=\"'+focus+'\"]')?.focus({preventScroll:true});\n" +
        " const total=nodes.reduce((a,n,i)=>a+(programIds.has(i)?n.count:0),0);\n" +
        " status(programIds.size?'\u0412\u044b\u0431\u0440\u0430\u043d\u043e \u0423\u041f: '+programIds.size+'   \u00b7   \u041e\u043f\u0435\u0440\u0430\u0446\u0438\u0439: '+total:'\u0412\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u044b \u0434\u043b\u044f \u0432\u044b\u0432\u043e\u0434\u0430');\n" +
        " document.querySelector('[data-do=advance]').disabled=!programIds.size\n" +
        "}\n" +
        "function chooseBranch(i){\n" +
        " const n=nodes[i],sub=nodes.slice(i,n.end).map((v,j)=>v.count?i+j:-1).filter(k=>k>=0);\n" +
        " const turnOn=n.count?!programIds.has(i):!sub.every(k=>programIds.has(k));\n" +
        " for(const key of sub)turnOn?programIds.add(key):programIds.delete(key);\n" +
        " drawTree('node:'+i)\n" +
        "}\n" +
        "const flags=()=>[prefs.num,prefs.desc,prefs.full,prefs.z].map(bit);\n" +
        "function nameFields(items){\n" +
        " return items.map((j,i)=>'<div class=\"fields\"><div><strong>'+esc(j.path)+'</strong><span class=\"tiny\">'+esc(j.info)+'</span></div><label class=\"num\">O<input type=\"text\" data-num=\"'+i+'\" inputmode=\"numeric\" maxlength=\"8\" aria-label=\"\u041d\u043e\u043c\u0435\u0440 \u0423\u041f '+(i+1)+'\" value=\"'+esc(j.num)+'\" autocomplete=\"off\" spellcheck=\"false\"></label></div>').join('')\n" +
        "}\n" +
        "function validNumbers(numbers){\n" +
        " if(!numbers.every(n=>/^\\d{1,8}$/.test(n)&&+n>0)){notice('\u0423\u043a\u0430\u0436\u0438\u0442\u0435 \u0434\u043b\u044f \u043a\u0430\u0436\u0434\u043e\u0439 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u044b \u043d\u043e\u043c\u0435\u0440 \u043e\u0442 1 \u0434\u043e 99999999.');return false}\n" +
        " if(new Set(numbers.map(Number)).size!==numbers.length){notice('\u0423\u043a\u0430\u0436\u0438\u0442\u0435 \u0440\u0430\u0437\u043d\u044b\u0435 \u043d\u043e\u043c\u0435\u0440\u0430 \u0423\u041f. \u0412\u0435\u0434\u0443\u0449\u0438\u0435 \u043d\u0443\u043b\u0438 \u043d\u0435 \u043c\u0435\u043d\u044f\u044e\u0442 \u043d\u043e\u043c\u0435\u0440.');return false}\n" +
        " return true\n" +
        "}\n" +
        "function selectedDialog(){\n" +
        " dialog('selected','\u0412\u044b\u0431\u0440\u0430\u043d\u043d\u044b\u0435 \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u0438','<p class=\"desc\">\u041f\u0440\u043e\u0432\u0435\u0440\u044c\u0442\u0435 \u043d\u043e\u043c\u0435\u0440\u0430 \u0423\u041f. \u0418\u043c\u0435\u043d\u0430 \u043f\u0430\u043f\u043e\u043a NX \u043e\u0441\u0442\u0430\u043d\u0443\u0442\u0441\u044f \u043f\u0440\u0435\u0436\u043d\u0438\u043c\u0438.</p>'+nameFields(opMode),\n" +
        " btn('dismiss','\u041e\u0442\u043c\u0435\u043d\u0430','','btn')+action('selectedGo','\u0414\u0430\u043b\u0435\u0435','next'),true,'select')\n" +
        "}\n" +
        "\n" +
        "\n" +
        "function showCatalog(data){\n" +
        " const [ini,note,num,...rest]=data;\n" +
        " jobs=rows(rest.splice(0,+num*4),4).map(([name,path,info,prev])=>({name,path,info,prev:+prev}));\n" +
        " posts=rows(rest,4).map(([name,tcl,def,ext])=>({name,tcl,def,ext}));\n" +
        " postMap=jobs.map(j=>j.prev);pick=postMap.every(x=>x===postMap[0])?postMap[0]:-1;\n" +
        " const tools=btn('edit','\u041f\u0443\u0442\u0438 \u043a \u043f\u043e\u0441\u0442\u0430\u043c','folder')+icon('reload','refresh','\u041e\u0431\u043d\u043e\u0432\u0438\u0442\u044c \u0441\u043f\u0438\u0441\u043e\u043a \u043f\u043e\u0441\u0442\u043e\u0432');\n" +
        " const left=pane('\u041f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u043e\u0440\u044b',posts.length,tools,'<div id=\"posts\" class=\"scroll\"></div>'+\n" +
        " '<div class=\"folderline\"><span title=\"'+esc(ini)+'\" class=\"cut\">'+esc(ini.split(/[\\\\/]/).pop())+'</span>'+btn('ini','\u041e\u0442\u043a\u0440\u044b\u0442\u044c INI','edit')+'</div>');\n" +
        " const right=pane('\u041d\u0430\u0437\u043d\u0430\u0447\u0435\u043d\u0438\u044f',jobs.length,'','<div id=\"assignments\" class=\"scroll stack\"></div>'+\n" +
        " '<div class=\"bottom\">'+block('split','split','\u0420\u0430\u0437\u043d\u044b\u0435 \u043f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u043e\u0440\u044b','\u041d\u0430\u0437\u043d\u0430\u0447\u0438\u0442\u044c \u043f\u043e\u0441\u0442 \u0434\u043b\u044f \u043a\u0430\u0436\u0434\u043e\u0439 \u0423\u041f',!posts.length)+'</div>');\n" +
        " page(1,'\u0412\u044b\u0431\u043e\u0440 \u043f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u043e\u0440\u0430','\u0412\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u043e\u0434\u0438\u043d \u043f\u043e\u0441\u0442 \u0434\u043b\u044f \u0432\u0441\u0435\u0445 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c \u0438\u043b\u0438 \u043d\u0430\u0437\u043d\u0430\u0447\u044c\u0442\u0435 \u043e\u0442\u0434\u0435\u043b\u044c\u043d\u044b\u0435.','\u041d\u0430\u0439\u0442\u0438 \u043f\u043e\u0441\u0442 \u0438\u043b\u0438 \u043f\u0443\u0442\u044c',left+right,action('advance','\u0414\u0430\u043b\u0435\u0435','next',true));\n" +
        " drawPosts();if(note)notice(note,'\u041d\u0430\u0441\u0442\u0440\u043e\u0439\u043a\u0438 \u043f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u043e\u0440\u043e\u0432')\n" +
        "}\n" +
        "function drawPosts(){\n" +
        " const q=query();\n" +
        " $('posts').innerHTML=posts.map((p,i)=>{\n" +
        "   if(q&&!lower([p.name,p.tcl,p.def].join(' ')).includes(q))return '';\n" +
        "   return '<button class=\"item'+(i===pick?' on':'')+'\" data-do=\"post:'+i+'\" aria-pressed=\"'+(i===pick)+'\" title=\"'+esc(p.tcl+'\\n'+p.def)+'\"><span class=\"ico\">'+svg('code')+'</span><span class=\"grow\"><strong>'+esc(p.name)+'</strong><small>'+esc(p.tcl.split(/[\\\\/]/).pop())+'</small></span><span class=\"count\">'+esc(p.ext||'\u2014')+'</span>'+(i===pick?svg('check'):'')+'</button>'\n" +
        " }).join('')||hint(q?'\u041f\u043e\u0441\u0442 \u043d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d':'\u0414\u043e\u0431\u0430\u0432\u044c\u0442\u0435 \u043f\u043e\u0441\u0442 \u0447\u0435\u0440\u0435\u0437 \u00ab\u041f\u0443\u0442\u0438 \u043a \u043f\u043e\u0441\u0442\u0430\u043c\u00bb.');\n" +
        " $('assignments').innerHTML=jobs.map((j,i)=>'<div class=\"job\" title=\"'+esc(j.path+'\\n'+j.info)+'\">'+svg('file')+'<div class=\"grow\">'+esc(j.name)+(postMap[i]>=0?esc(posts[postMap[i]].ext):'')+'<span class=\"tiny\">'+esc(posts[postMap[i]]?.name||'\u041f\u043e\u0441\u0442 \u043d\u0435 \u0432\u044b\u0431\u0440\u0430\u043d')+'</span></div></div>').join('');\n" +
        " const count=postMap.filter(i=>i>=0).length;status('\u041f\u043e\u0441\u0442 \u0432\u044b\u0431\u0440\u0430\u043d \u0434\u043b\u044f '+count+' \u0438\u0437 '+jobs.length+' \u0423\u041f','code');\n" +
        " document.querySelector('[data-do=advance]').disabled=count!==jobs.length\n" +
        "}\n" +
        "function splitDialog(){\n" +
        " const body=jobs.map((j,i)=>'<label class=\"fields\"><span><strong>'+esc(j.name)+'</strong><span class=\"tiny\">'+esc(j.path)+'</span></span><select data-map=\"'+i+'\"><option value=\"-1\">\u0412\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u043f\u043e\u0441\u0442</option>'+\n" +
        " posts.map((p,k)=>'<option value=\"'+k+'\"'+(postMap[i]===k?' selected':'')+'>'+esc(p.name+' \u00b7 '+p.tcl.split(/[\\\\/]/).pop())+'</option>').join('')+'</select></label>').join('');\n" +
        " dialog('split','\u041f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u043e\u0440\u044b \u0434\u043b\u044f \u0423\u041f',body,btn('dismiss','\u041e\u0442\u043c\u0435\u043d\u0430','','btn')+action('map','\u041f\u0440\u0438\u043c\u0435\u043d\u0438\u0442\u044c'),true,'split')\n" +
        "}\n" +
        "function output(data){\n" +
        " const [project,save,last,mode,size,...rest]=data;\n" +
        " jobs=rows(rest,3).map(([name,ext,post],i)=>({name,ext,post,path:jobs[i].path,info:jobs[i].info}));\n" +
        " out={project,save:save==='1',last,mode,size,bin:false,names:null,calls:null,offsets:null,manual:jobs.map(j=>/^O\\d{1,8}$/i.test(j.name)?j.name.slice(1):'')};\n" +
        " targets=[];selected=null;ongoing=true;warn='';\n" +
        " const left=pane('\u0421\u0442\u0430\u043d\u043a\u0438',null,btn('edit','\u041f\u0430\u043f\u043a\u0438 \u0441\u0442\u0430\u043d\u043a\u043e\u0432','folder')+btn('drives','\u041d\u043e\u0441\u0438\u0442\u0435\u043b\u044c','usb'),\n" +
        " '<div class=\"scroll\" id=\"machineList\"></div><div class=\"folderline\" id=\"manual\"></div><div id=\"chosen\"></div>');\n" +
        " const right=pane('\u041f\u0430\u0440\u0430\u043c\u0435\u0442\u0440\u044b \u0432\u044b\u0432\u043e\u0434\u0430',null,'','<div class=\"scroll\" id=\"options\">'+\n" +
        " '<div class=\"opt\">'+toggle('save','\u041a\u043e\u043f\u0438\u044f \u0432 \u043f\u0430\u043f\u043a\u0443 \u043f\u0440\u043e\u0435\u043a\u0442\u0430',project||'\u041f\u0440\u043e\u0435\u043a\u0442 \u043d\u0435 \u0441\u043e\u0445\u0440\u0430\u043d\u0451\u043d. \u0421\u043d\u0438\u043c\u0438\u0442\u0435 \u0433\u0430\u043b\u043e\u0447\u043a\u0443 \u0434\u043b\u044f \u0432\u044b\u0432\u043e\u0434\u0430 \u0431\u0435\u0437 \u043a\u043e\u043f\u0438\u0438.',out.save)+'</div>'+\n" +
        " '<div class=\"opt\">'+toggle('bin','FANUCPRG.BIN','\u0421\u043e\u0437\u0434\u0430\u0442\u044c \u043a\u043e\u043d\u0442\u0435\u0439\u043d\u0435\u0440 \u0432\u043c\u0435\u0441\u0442\u0435 \u0441 \u0444\u0430\u0439\u043b\u0430\u043c\u0438 \u0423\u041f')+\n" +
        " '<div id=\"binSettings\" hidden class=\"bin\"><select id=\"binMode\" aria-label=\"\u0420\u0435\u0436\u0438\u043c BIN\"><option value=\"merge\">\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u0438\u043b\u0438 \u043e\u0431\u043d\u043e\u0432\u0438\u0442\u044c \u0423\u041f</option><option value=\"new\">\u041d\u043e\u0432\u044b\u0439 BIN \u0438\u0437 \u0432\u044b\u0431\u0440\u0430\u043d\u043d\u044b\u0445 \u0423\u041f</option></select>'+\n" +
        " '<label>\u0420\u0430\u0437\u043c\u0435\u0440 \u0423\u041f, \u041c\u0411<input id=\"size\" type=\"number\" min=\"1\" max=\"2048\" step=\"1\" list=\"sizes\" value=\"'+esc(size)+'\"><datalist id=\"sizes\"><option value=\"2\"><option value=\"4\"><option value=\"8\"></datalist></label><small id=\"binHint\"></small></div></div>'+\n" +
        " '<div class=\"opt\" id=\"outputActions\"></div></div>');\n" +
        " const postNames=Array.from(new Set(jobs.map(j=>j.post))).join(', ');\n" +
        " page(2,'\u0412\u044b\u0432\u043e\u0434 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c',postNames+'   \u00b7   '+jobs.map(j=>j.name+j.ext).join(', '),'\u041d\u0430\u0439\u0442\u0438 \u0441\u0442\u0430\u043d\u043e\u043a',left+right,action('submit','\u0412\u044b\u0432\u0435\u0441\u0442\u0438','next',true));\n" +
        " $('binMode').value=mode;\n" +
        " updateBin();drawActions();drawMachines()\n" +
        "}\n" +
        "function updateBin(){\n" +
        " $('binHint').textContent=out.mode==='new'?'\u041e\u0441\u0442\u0430\u043b\u044c\u043d\u044b\u0435 \u0423\u041f \u0432 \u0441\u0443\u0449\u0435\u0441\u0442\u0432\u0443\u044e\u0449\u0435\u043c BIN \u0431\u0443\u0434\u0443\u0442 \u0443\u0434\u0430\u043b\u0435\u043d\u044b \u043f\u043e\u0441\u043b\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u0438\u044f \u0437\u0430\u043c\u0435\u043d\u044b.':'\u041e\u0441\u0442\u0430\u043b\u044c\u043d\u044b\u0435 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u044b \u0432 BIN \u0441\u043e\u0445\u0440\u0430\u043d\u044f\u044e\u0442\u0441\u044f.';\n" +
        "}\n" +
        "const currentNames=()=>out.names?out.names.map(n=>'O'+n):jobs.map(j=>j.name);\n" +
        "function drawActions(){\n" +
        " const names=currentNames();\n" +
        " $('outputActions').innerHTML=block('names','edit','\u041d\u0430\u0437\u043d\u0430\u0447\u0438\u0442\u044c \u0438\u043c\u044f \u0423\u041f',out.names?names.join(', '):'\u0421\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c \u0438\u0441\u0445\u043e\u0434\u043d\u044b\u0435 \u0438\u043c\u0435\u043d\u0430')+\n" +
        " block('calls','chain','\u0412\u044b\u0437\u043e\u0432 \u043f\u043e\u0434\u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c',jobs.length<2?'\u0422\u0440\u0435\u0431\u0443\u0435\u0442\u0441\u044f \u043d\u0435 \u043c\u0435\u043d\u0435\u0435 \u0434\u0432\u0443\u0445 \u0423\u041f':out.calls?out.calls.map(i=>names[i]).join(' \u2192 '):'M98 \u0432\u044b\u043a\u043b\u044e\u0447\u0435\u043d',jobs.length<2)+\n" +
        " block('offsets','axes','\u041e\u0431\u0440\u0430\u0431\u043e\u0442\u043a\u0430 \u043f\u043e \u043f\u0440\u0438\u0432\u044f\u0437\u043a\u0430\u043c',out.offsets?out.offsets.map(i=>'G'+(53+i)).join(' \u2192 '):'G54\u2013G59 \u00b7 \u0432\u044b\u043a\u043b\u044e\u0447\u0435\u043d\u0430');\n" +
        " status('\u041a \u0432\u044b\u0432\u043e\u0434\u0443: '+jobs.length+' \u0423\u041f'+(out.bin?'  +  BIN':''),'file')\n" +
        "}\n" +
        "function drawMachines(){\n" +
        " const q=query();\n" +
        " let matches=targets.map((m,i)=>{\n" +
        "   if(q&&!lower(m.name+' '+m.path).includes(q))return '';\n" +
        "   const on=selected?.kind==='machine'&&selected.path===m.path&&!m.off;\n" +
        "   return '<button type=\"button\" class=\"station'+(on?' on':'')+'\" data-do=\"machine:'+i+'\" title=\"'+esc(m.path)+'\" aria-pressed=\"'+on+'\"'+disabled(m.off)+'>'+svg(on?'check':'mill')+'<span class=\"cut\">'+esc(m.name)+'</span></button>'\n" +
        " }).join('');\n" +
        " $('machineList').innerHTML=(matches?'<div class=\"stationgrid\">'+matches+'</div>':'')+\n" +
        " (ongoing?'<div class=\"wait\" role=\"status\" title=\"'+esc(warn)+'\">\u041f\u043e\u0436\u0430\u043b\u0443\u0439\u0441\u0442\u0430, \u043f\u043e\u0434\u043e\u0436\u0434\u0438\u0442\u0435</div>':!matches?hint(q?'\u0421\u0442\u0430\u043d\u043e\u043a \u043d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d':'\u0423\u043a\u0430\u0436\u0438\u0442\u0435 \u043f\u0430\u043f\u043a\u0443 \u0441\u043e \u0441\u0442\u0430\u043d\u043a\u0430\u043c\u0438 \u0438\u043b\u0438 \u0432\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u043f\u0430\u043f\u043a\u0443 \u0432\u044b\u0432\u043e\u0434\u0430.'):'');\n" +
        " $('manual').classList.toggle('on',selected?.kind==='folder');\n" +
        " $('manual').innerHTML='<span><small>\u0414\u0440\u0443\u0433\u0430\u044f \u043f\u0430\u043f\u043a\u0430</small><span class=\"cut\" title=\"'+esc(out.last)+'\">'+esc(out.last||'\u041f\u0430\u043f\u043a\u0430 \u043d\u0435 \u0432\u044b\u0431\u0440\u0430\u043d\u0430')+'</span></span>'+\n" +
        " (out.last?btn('last','\u0418\u0441\u043f\u043e\u043b\u044c\u0437\u043e\u0432\u0430\u0442\u044c','','btn'):'')+btn('browse','\u0412\u044b\u0431\u0440\u0430\u0442\u044c\u2026','folder','btn');\n" +
        " const text=selected?selected.name+'  \u00b7  '+selected.path:'\u0412\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u043c\u0435\u0441\u0442\u043e \u0441\u043e\u0445\u0440\u0430\u043d\u0435\u043d\u0438\u044f';\n" +
        " $('chosen').innerHTML=svg(selected?'check':'info')+'<span class=\"cut\" title=\"'+esc(text)+'\">'+esc(text)+'</span>';\n" +
        " document.querySelector('[data-do=submit]').disabled=!selected\n" +
        "}\n" +
        "function namesDialog(){\n" +
        " dialog('names','\u041d\u043e\u043c\u0435\u0440\u0430 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c','<p class=\"desc\">\u041d\u043e\u043c\u0435\u0440 \u043c\u0435\u043d\u044f\u0435\u0442\u0441\u044f \u0432 \u0444\u0430\u0439\u043b\u0435 \u0423\u041f \u0438 \u0432 \u0435\u0433\u043e \u0438\u043c\u0435\u043d\u0438. \u041f\u0430\u043f\u043a\u0438 \u0432 NX \u0441\u043e\u0445\u0440\u0430\u043d\u044f\u044e\u0442 \u0441\u0432\u043e\u0438 \u043d\u0430\u0437\u0432\u0430\u043d\u0438\u044f.</p>'+\n" +
        " nameFields(jobs.map((j,i)=>({path:j.name,info:j.path,num:out.manual[i]}))),\n" +
        " btn('disable','\u0418\u0441\u0445\u043e\u0434\u043d\u044b\u0435 \u0438\u043c\u0435\u043d\u0430')+btn('dismiss','\u041e\u0442\u043c\u0435\u043d\u0430','','btn')+action('nameSave','\u041f\u0440\u0438\u043c\u0435\u043d\u0438\u0442\u044c'),true,'edit')\n" +
        "}\n" +
        "function editDialog(data){\n" +
        " editKind=data[0];const root=editKind==='root';editor=rows(data.slice(2),3).map(([name,path,def],i)=>({id:String(i),name,path,def}));edited=0;\n" +
        " dialog('editor',root?'\u041f\u0430\u043f\u043a\u0438 \u0441\u0442\u0430\u043d\u043a\u043e\u0432':'\u041f\u0443\u0442\u0438 \u043a \u043f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u043e\u0440\u0430\u043c','<p class=\"desc\">'+(root?'\u0421\u0442\u0430\u043d\u043a\u0430\u043c\u0438 \u0441\u0447\u0438\u0442\u0430\u044e\u0442\u0441\u044f \u043f\u043e\u0434\u043f\u0430\u043f\u043a\u0438 \u0441 \u0447\u0438\u0441\u043b\u043e\u0432\u044b\u043c\u0438 \u043d\u0430\u0437\u0432\u0430\u043d\u0438\u044f\u043c\u0438.':'\u0417\u0430\u0434\u0430\u0439\u0442\u0435 \u043d\u0430\u0437\u0432\u0430\u043d\u0438\u0435 \u0438 \u0432\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u0444\u0430\u0439\u043b\u044b TCL \u0438 DEF.')+'</p>'+\n" +
        " '<div class=\"editgrid\"><div class=\"editlist\" id=\"editlist\"></div><div id=\"editform\" class=\"editform\"></div></div>'+\n" +
        " '<div class=\"tiny cut\" title=\"'+esc(data[1])+'\">'+esc(data[1])+'</div>',\n" +
        " btn('add','\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c','plus')+btn('dismiss','\u041e\u0442\u043c\u0435\u043d\u0430','','btn')+action('editSave','\u0421\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c'),true,'folder');\n" +
        " drawEditor()\n" +
        "}\n" +
        "function drawEditor(){\n" +
        " const current=editor[edited],root=editKind==='root';\n" +
        " $('editlist').innerHTML=editor.map((r,i)=>'<button data-do=\"row:'+i+'\" class=\"item'+(edited===i?' on':'')+'\"><span class=\"cut\">'+esc(r.name||'\u0411\u0435\u0437 \u043d\u0430\u0437\u0432\u0430\u043d\u0438\u044f')+'</span></button>').join('')||hint('\u0421\u043f\u0438\u0441\u043e\u043a \u043f\u0443\u0441\u0442');\n" +
        " const field=(title,key,kind='')=>'<label>'+title+'<span><input type=\"text\" data-field=\"'+key+'\" spellcheck=\"false\" value=\"'+esc(current[key])+'\">'+(kind?icon('pick:'+kind,'folder','\u041e\u0431\u0437\u043e\u0440'):'')+'</span></label>';\n" +
        " $('editform').innerHTML=current?field('\u041d\u0430\u0437\u0432\u0430\u043d\u0438\u0435','name')+field(root?'\u041f\u0430\u043f\u043a\u0430 \u0441\u043e \u0441\u0442\u0430\u043d\u043a\u0430\u043c\u0438':'\u0424\u0430\u0439\u043b TCL','path',root?'root':'tcl')+(root?'':field('\u0424\u0430\u0439\u043b DEF','def','def'))+btn('remove','\u0423\u0431\u0440\u0430\u0442\u044c \u0438\u0437 \u0441\u043f\u0438\u0441\u043a\u0430','close'):'<p class=\"desc\">\u041d\u0430\u0436\u043c\u0438\u0442\u0435 \u00ab\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c\u00bb, \u0447\u0442\u043e\u0431\u044b \u0443\u043a\u0430\u0437\u0430\u0442\u044c \u043f\u0443\u0442\u044c.</p>'\n" +
        "}\n" +
        "function sorting(kind){\n" +
        " let call=kind==='calls';\n" +
        " moves=call?(out.calls||jobs.map((_,i)=>i)).slice():(out.offsets||[1,2]).slice();\n" +
        " dialog(kind,call?'\u0412\u044b\u0437\u043e\u0432 \u043f\u043e\u0434\u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c':'\u041e\u0431\u0440\u0430\u0431\u043e\u0442\u043a\u0430 \u043f\u043e \u043f\u0440\u0438\u0432\u044f\u0437\u043a\u0430\u043c','<p class=\"desc\">'+\n" +
        " (call?'\u041f\u0435\u0440\u0432\u0430\u044f \u0423\u041f \u0432\u044b\u0437\u044b\u0432\u0430\u0435\u0442 \u043e\u0441\u0442\u0430\u043b\u044c\u043d\u044b\u0435 \u0432 \u0437\u0430\u0434\u0430\u043d\u043d\u043e\u043c \u043f\u043e\u0440\u044f\u0434\u043a\u0435 \u0447\u0435\u0440\u0435\u0437 M98. \u0414\u043b\u044f \u0438\u0437\u043c\u0435\u043d\u0435\u043d\u0438\u044f \u043f\u043e\u0440\u044f\u0434\u043a\u0430 \u043f\u0435\u0440\u0435\u0442\u0430\u0449\u0438\u0442\u0435 \u0441\u0442\u0440\u043e\u043a\u0443 \u0438\u043b\u0438 \u0438\u0441\u043f\u043e\u043b\u044c\u0437\u0443\u0439\u0442\u0435 \u0441\u0442\u0440\u0435\u043b\u043a\u0438.':'\u0412\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u043f\u0440\u0438\u0432\u044f\u0437\u043a\u0438 \u0432 \u043d\u0443\u0436\u043d\u043e\u043c \u043f\u043e\u0440\u044f\u0434\u043a\u0435. \u041a\u0430\u0436\u0434\u044b\u0439 \u0438\u043d\u0441\u0442\u0440\u0443\u043c\u0435\u043d\u0442 \u043e\u0442\u0440\u0430\u0431\u043e\u0442\u0430\u0435\u0442 \u043f\u043e \u0441\u043f\u0438\u0441\u043a\u0443 \u0434\u043e \u0441\u043c\u0435\u043d\u044b \u0438\u043d\u0441\u0442\u0440\u0443\u043c\u0435\u043d\u0442\u0430.')+'</p><div id=\"slots\"></div><div id=\"order\"></div>',\n" +
        " btn('disable','\u041e\u0442\u043a\u043b\u044e\u0447\u0438\u0442\u044c')+btn('dismiss','\u041e\u0442\u043c\u0435\u043d\u0430','','btn')+action('sortSave','\u041f\u0440\u0438\u043c\u0435\u043d\u0438\u0442\u044c'),true,call?'chain':'axes');drawOrder()\n" +
        "}\n" +
        "function drawOrder(){\n" +
        " const call=modal==='calls',names=currentNames();\n" +
        " $('slots').innerHTML=call?'':'<div class=\"slots\">'+[1,2,3,4,5,6].map(i=>btn('slot:'+i,'G'+(53+i),'plus','subbtn',moves.includes(i))).join('')+'</div>';\n" +
        " $('order').innerHTML=moves.map((m,i)=>'<div draggable=\"true\" class=\"sort\" data-sort=\"'+i+'\"><span class=\"ico\">'+svg('drag')+'</span><span class=\"grow\">'+(i+1)+'.   '+(call?esc(names[m])+(i===0?'  \u00b7  \u0413\u043b\u0430\u0432\u043d\u0430\u044f \u0423\u041f':''):'G'+(53+m)+'  \u00b7  \u041f\u0440\u0438\u0432\u044f\u0437\u043a\u0430 '+m)+'</span>'+\n" +
        " icon('first:'+i,'first','\u0412 \u043d\u0430\u0447\u0430\u043b\u043e',!i)+icon('up:'+i,'up','\u0412\u044b\u0448\u0435',!i)+icon('down:'+i,'down','\u041d\u0438\u0436\u0435',i===moves.length-1)+icon('lastrow:'+i,'last','\u0412 \u043a\u043e\u043d\u0435\u0446',i===moves.length-1)+\n" +
        " (!call?icon('del:'+i,'close','\u0423\u0431\u0440\u0430\u0442\u044c'):'')+'</div>').join('')||hint('\u0414\u043e\u0431\u0430\u0432\u044c\u0442\u0435 \u043f\u0440\u0438\u0432\u044f\u0437\u043a\u0443');\n" +
        " document.querySelector('[data-do=sortSave]').disabled=!moves.length\n" +
        "}\n" +
        "function move(i,to){if(to>=0&&to<moves.length&&i>=0&&i<moves.length){moves.splice(to,0,moves.splice(i,1)[0]);drawOrder()}}\n" +
        "function checkCallNames(names){\n" +
        " const nums=names.map(n=>Number(n.slice(1)));\n" +
        " return names.every(n=>/^O\\d{1,8}$/i.test(n))&&nums.every(n=>n>=1&&n<=9999)&&new Set(nums).size===names.length\n" +
        "}\n" +
        "function submit(){\n" +
        " if(!selected)return;\n" +
        " if(out.bin&&(!Number.isInteger(+out.size)||+out.size<1||+out.size>2048)){notice('\u0420\u0430\u0437\u043c\u0435\u0440 \u0423\u041f \u0432 BIN \u0434\u043e\u043b\u0436\u0435\u043d \u0431\u044b\u0442\u044c \u0446\u0435\u043b\u044b\u043c \u0447\u0438\u0441\u043b\u043e\u043c \u043e\u0442 1 \u0434\u043e 2048 \u041c\u0411.');return}\n" +
        " if(out.save&&!out.project){notice('\u0421\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u0435 \u043f\u0440\u043e\u0435\u043a\u0442 \u0438\u043b\u0438 \u043e\u0442\u043a\u043b\u044e\u0447\u0438\u0442\u0435 \u043a\u043e\u043f\u0438\u044e \u0432 \u043f\u0430\u043f\u043a\u0443 \u043f\u0440\u043e\u0435\u043a\u0442\u0430.');return}\n" +
        " request('submit',selected.kind,selected.path,bit(out.save),bit(!!out.names),out.bin?out.mode:'off',out.size,(out.calls||[]).join(','),(out.offsets||[]).join(','),...(out.names||[]))\n" +
        "}\n" +
        "\n" +
        "\n" +
        "// Shared WebView2 preference. Saving requires a click, never the initial render.\n" +
        "function backgroundOption(title, place, save) {\n" +
        " const d=document.createElement('dialog');\n" +
        " d.id='wv-dialog';d.setAttribute('aria-labelledby','wv-heading');d.setAttribute('aria-describedby','wv-note');\n" +
        " const line='<label class=\"wv-line\"><input id=\"wv-keep\" type=\"checkbox\" checked><svg class=\"wv-tick\" viewBox=\"0 0 18 18\" aria-hidden=\"true\"><path d=\"M4.4 9l3.1 3.1 6-6.3\"/></svg><span><strong>\u041e\u0441\u0442\u0430\u0432\u0438\u0442\u044c WebView2 \u0440\u0430\u0431\u043e\u0442\u0430\u0442\u044c \u0432 \u0444\u043e\u043d\u0435</strong><small>\u0414\u043b\u044f \u0443\u0441\u043a\u043e\u0440\u0435\u043d\u0438\u044f \u0440\u0430\u0431\u043e\u0442\u044b \u0441\u043a\u0440\u0438\u043f\u0442\u0430</small></span></label>';\n" +
        " d.innerHTML='<div class=\"wv-top\"><span></span><button type=\"button\" id=\"wv-dismiss\" title=\"\u0417\u0430\u043a\u0440\u044b\u0442\u044c \u0431\u0435\u0437 \u0441\u043e\u0445\u0440\u0430\u043d\u0435\u043d\u0438\u044f\" aria-label=\"\u0417\u0430\u043a\u0440\u044b\u0442\u044c \u0431\u0435\u0437 \u0441\u043e\u0445\u0440\u0430\u043d\u0435\u043d\u0438\u044f\"><svg viewBox=\"0 0 24 24\"><path d=\"M6 6l12 12M6 18 18 6\"/></svg></button></div>'+\n" +
        " '<div class=\"wv-body\"><h2 id=\"wv-heading\">\u0411\u044b\u0441\u0442\u0440\u044b\u0439 \u0437\u0430\u043f\u0443\u0441\u043a \u0441\u043a\u0440\u0438\u043f\u0442\u043e\u0432</h2><p id=\"wv-note\">\u0415\u0441\u043b\u0438 \u043e\u0441\u0442\u0430\u0432\u0438\u0442\u044c \u0433\u0430\u043b\u043e\u0447\u043a\u0443, WebView2 \u043e\u0441\u0442\u0430\u043d\u0435\u0442\u0441\u044f \u0432 \u043e\u043f\u0435\u0440\u0430\u0442\u0438\u0432\u043d\u043e\u0439 \u043f\u0430\u043c\u044f\u0442\u0438 \u0434\u043e \u0432\u044b\u0445\u043e\u0434\u0430 \u0438\u0437 NX. \u041d\u0430\u0441\u0442\u0440\u043e\u0439\u043a\u0430 \u043e\u0431\u0449\u0430\u044f \u0434\u043b\u044f \u0432\u0441\u0435\u0445 \u0441\u043a\u0440\u0438\u043f\u0442\u043e\u0432, \u043a\u043e\u0442\u043e\u0440\u044b\u0435 \u043f\u043e\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u044e\u0442 \u0431\u044b\u0441\u0442\u0440\u044b\u0439 \u0437\u0430\u043f\u0443\u0441\u043a.</p>'+\n" +
        " line+'<p id=\"wv-alert\" role=\"alert\" hidden></p><div class=\"wv-actions\"><button type=\"button\" id=\"wv-apply\">\u041f\u0440\u043e\u0434\u043e\u043b\u0436\u0438\u0442\u044c</button></div></div>';\n" +
        " d.querySelector('.wv-top span').textContent=title;\n" +
        " document.body.append(d);\n" +
        " const input=d.querySelector('input'),ok=d.querySelector('#wv-apply'),dismiss=d.querySelector('#wv-dismiss'),err=d.querySelector('#wv-alert');\n" +
        " let state=-1,asked=false,waiting=false,shortcut=null,inline=null,timer=0;\n" +
        " const sync=()=>{input.checked=state!==0;if(inline)inline.checked=state===1;};\n" +
        " function open(first=false){\n" +
        "  if(d.open)return;\n" +
        "  sync();err.hidden=true;ok.textContent=first?'\u041f\u0440\u043e\u0434\u043e\u043b\u0436\u0438\u0442\u044c':'\u041f\u0440\u0438\u043c\u0435\u043d\u0438\u0442\u044c';\n" +
        "  d.querySelector('h2').textContent=first?'\u0411\u044b\u0441\u0442\u0440\u044b\u0439 \u0437\u0430\u043f\u0443\u0441\u043a \u0441\u043a\u0440\u0438\u043f\u0442\u043e\u0432':'\u041d\u0430\u0441\u0442\u0440\u043e\u0439\u043a\u0438 WebView2';\n" +
        "  d.showModal();input.focus({preventScroll:true});\n" +
        " }\n" +
        " function remember(value){\n" +
        "  if(waiting)return;\n" +
        "  waiting=ok.disabled=dismiss.disabled=input.disabled=true;\n" +
        "  if(inline)inline.disabled=true;\n" +
        "  timer=setTimeout(()=>result(null),3000);\n" +
        "  save(value);\n" +
        " }\n" +
        " function result(value){\n" +
        "  if(!waiting)return;\n" +
        "  clearTimeout(timer);waiting=ok.disabled=dismiss.disabled=input.disabled=false;\n" +
        "  if(inline)inline.disabled=false;\n" +
        "  if(value===0||value===1){state=value;sync();if(d.open)d.close();}\n" +
        "  else{\n" +
        "   sync();if(!d.open)open();\n" +
        "   err.textContent='\u041d\u0435 \u0443\u0434\u0430\u043b\u043e\u0441\u044c \u0441\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c \u0432\u044b\u0431\u043e\u0440. \u041f\u0440\u043e\u0432\u0435\u0440\u044c\u0442\u0435 \u043f\u0440\u0430\u0432\u0430 \u0442\u0435\u043a\u0443\u0449\u0435\u0433\u043e \u043f\u043e\u043b\u044c\u0437\u043e\u0432\u0430\u0442\u0435\u043b\u044f Windows.';err.hidden=false;\n" +
        "  }\n" +
        " }\n" +
        " function update(choice,initial=true){\n" +
        "  if(![-1,0,1].includes(choice)||waiting)return;\n" +
        "  state=choice;sync();\n" +
        "  if(initial&&choice===-1&&!asked){asked=true;open(true);}\n" +
        " }\n" +
        " function reset(){if(d.open)d.close();asked=false;}\n" +
        " dismiss.onclick=()=>{if(!waiting)d.close()};\n" +
        " ok.onclick=()=>remember(input.checked);\n" +
        " d.addEventListener('cancel',e=>{if(waiting)e.preventDefault()});\n" +
        " for(const name of ['keydown','change','input','keyup','mousedown','pointerup','dblclick'])d.addEventListener(name,e=>e.stopPropagation());\n" +
        " d.addEventListener('pointerdown',e=>e.stopPropagation());\n" +
        " d.addEventListener('click',e=>e.stopPropagation());\n" +
        " if(place==='#appearance'){\n" +
        "  const section=document.createElement('div');section.id='wv-inline';\n" +
        "  section.innerHTML=line.replace('wv-keep','wv-pref')+'<p>\u0414\u043e \u0432\u044b\u0445\u043e\u0434\u0430 \u0438\u0437 NX. \u041d\u0430\u0441\u0442\u0440\u043e\u0439\u043a\u0430 \u043e\u0431\u0449\u0430\u044f \u0434\u043b\u044f \u0432\u0441\u0435\u0445 \u0441\u043a\u0440\u0438\u043f\u0442\u043e\u0432 \u0441 \u0431\u044b\u0441\u0442\u0440\u044b\u043c \u0437\u0430\u043f\u0443\u0441\u043a\u043e\u043c.</p>';\n" +
        "  document.querySelector('#appearance .dialoginner').append(section);\n" +
        "  inline=section.querySelector('input');inline.onchange=e=>{e.stopPropagation();remember(inline.checked);};sync();\n" +
        " }else{\n" +
        "  const anchor=document.querySelector(place);\n" +
        "  shortcut=document.createElement('button');shortcut.type='button';shortcut.id='wv-options';\n" +
        "  shortcut.title='\u041d\u0430\u0441\u0442\u0440\u043e\u0439\u043a\u0438 WebView2';shortcut.setAttribute('aria-label',shortcut.title);shortcut.setAttribute('aria-haspopup','dialog');\n" +
        "  shortcut.innerHTML='<svg viewBox=\"0 0 24 24\"><path d=\"M4 6h4m4 0h8M4 12h9m4 0h3M4 18h3m4 0h9\"/><circle cx=\"10\" cy=\"6\" r=\"2\"/><circle cx=\"15\" cy=\"12\" r=\"2\"/><circle cx=\"9\" cy=\"18\" r=\"2\"/></svg>';\n" +
        "  shortcut.onpointerdown=e=>e.stopPropagation();\n" +
        "  shortcut.onclick=e=>{e.stopPropagation();open();};\n" +
        "  anchor.before(shortcut);\n" +
        " }\n" +
        " return {open,update,result,reset,shortcut};\n" +
        "}\n" +
        "const wv=backgroundOption('\u041f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u0438\u0440\u043e\u0432\u0430\u043d\u0438\u0435 \u2014 __VERSION__','#x',enabled=>send('wv',bit(enabled)));\n" +
        "// Compare resolved NX identities inside each program. A majority is a\n" +
        "// reference for display only. No coordinate system is chosen or modified.\n" +
        "function mcsReport(fields){\n" +
        " let pos=0,issues=[],hidden=0;\n" +
        " while(pos<fields.length){\n" +
        "   const program=fields[pos++],folder=fields[pos++],error=fields[pos++],count=Number(fields[pos++]);\n" +
        "   if(!Number.isSafeInteger(count)||count<0||pos+count*4>fields.length)throw Error('\u041d\u0435\u0432\u0435\u0440\u043d\u044b\u0435 \u0434\u0430\u043d\u043d\u044b\u0435 \u043f\u0440\u043e\u0432\u0435\u0440\u043a\u0438 MCS');\n" +
        "   const ops=[],groups=new Map(),names=new Map();\n" +
        "   let unknown=0;\n" +
        "   for(let i=0;i<count;i++){\n" +
        "     const operation=fields[pos++],key=fields[pos++],name=fields[pos++],reason=fields[pos++];\n" +
        "     let group=null;\n" +
        "     if(key){\n" +
        "       if(!groups.has(key)){\n" +
        "         const title=name||'(\u0431\u0435\u0437 \u043d\u0430\u0437\u0432\u0430\u043d\u0438\u044f)',index=(names.get(title)||0)+1;\n" +
        "         names.set(title,index);groups.set(key,{title,index,n:0})\n" +
        "       }\n" +
        "       group=groups.get(key);group.n++;\n" +
        "     }else unknown++;\n" +
        "     ops.push({no:i+1,operation,group,reason})\n" +
        "   }\n" +
        "   const byCount=[...groups.values()].sort((a,b)=>b.n-a.n);\n" +
        "   const ref=byCount[0]?.n*2>count-unknown?byCount[0]:null;\n" +
        "   const duplicate=[...names.values()].some(n=>n>1);\n" +
        "   for(const g of byCount){\n" +
        "     g.label=(/^MCS(?:\\b|[_\\d])/i.test(g.title)?'':'MCS ')+g.title;\n" +
        "     if(names.get(g.title)>1)g.label+=' \u00b7 \u043e\u0431\u044a\u0435\u043a\u0442 '+g.index;\n" +
        "   }\n" +
        "   if(ref)hidden+=ref.n;\n" +
        "   issues.push({folder,program,error,ops,unknown,byCount,ref,duplicate})\n" +
        " }\n" +
        " const mixed=issues.some(v=>v.byCount.length>1);\n" +
        " const summary=issues.length>1?'\u0423\u041f \u0434\u043b\u044f \u043f\u0440\u043e\u0432\u0435\u0440\u043a\u0438 \u2014 '+issues.length:\n" +
        "    mixed?'\u0420\u0430\u0437\u043d\u044b\u0435 MCS \u0432 \u043e\u0434\u043d\u043e\u0439 \u0423\u041f':'\u041d\u0435 \u0443\u0434\u0430\u043b\u043e\u0441\u044c \u043e\u043f\u0440\u0435\u0434\u0435\u043b\u0438\u0442\u044c MCS';\n" +
        " const controls='<div class=\"mcs-bar\"><strong>'+esc(summary)+'</strong>'+\n" +
        "   (hidden?'<label>\u0422\u043e\u043b\u044c\u043a\u043e \u0440\u0430\u0441\u0445\u043e\u0436\u0434\u0435\u043d\u0438\u044f<input type=\"checkbox\" id=\"mcs-filter\" checked></label>':'')+'</div>';\n" +
        " const chip=(label,n,cls)=>'<span class=\"mcs-chip '+cls+'\">'+esc(label)+'<b>'+n+' \u043e\u043f.</b></span>';\n" +
        " function section(v,only){\n" +
        "   const ref=v.ref;\n" +
        "   let title='<div class=\"mcs-program\"><h3>\u0423\u041f '+esc(v.program)+'</h3><span>'+svg('folder')+esc(v.folder)+'</span></div>';\n" +
        "   const chips=v.byCount.map(g=>chip(g.label,g.n,ref===g?'ref':'diff')).join('')+(v.unknown?chip('\u041d\u0435 \u043e\u043f\u0440\u0435\u0434\u0435\u043b\u0435\u043d\u0430',v.unknown,'unknown'):'');\n" +
        "   const list=v.ops.filter(op=>!only||!ref||op.group!==ref);\n" +
        "   const note=v.duplicate?'<p class=\"mcs-note\">\u0420\u0430\u0437\u043d\u044b\u0435 \u043e\u0431\u044a\u0435\u043a\u0442\u044b MCS \u0438\u043c\u0435\u044e\u0442 \u043e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u043e\u0435 \u0438\u043c\u044f. \u041d\u043e\u043c\u0435\u0440\u0430 \u043e\u0431\u044a\u0435\u043a\u0442\u043e\u0432 \u0434\u043e\u0431\u0430\u0432\u043b\u0435\u043d\u044b \u0434\u043b\u044f \u0441\u0440\u0430\u0432\u043d\u0435\u043d\u0438\u044f.</p>':'';\n" +
        "   const split=!ref&&v.byCount.length>1?'<p class=\"mcs-note\">\u041d\u0438 \u043e\u0434\u043d\u0430 MCS \u043d\u0435 \u0432\u0441\u0442\u0440\u0435\u0447\u0430\u0435\u0442\u0441\u044f \u0431\u043e\u043b\u044c\u0448\u0435 \u0447\u0435\u043c \u0432 \u043f\u043e\u043b\u043e\u0432\u0438\u043d\u0435 \u0440\u0430\u0441\u043f\u043e\u0437\u043d\u0430\u043d\u043d\u044b\u0445 \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u0439. \u041f\u0440\u043e\u0432\u0435\u0440\u044c\u0442\u0435 \u0432\u0441\u0435 \u043f\u0440\u0438\u0432\u044f\u0437\u043a\u0438.</p>':'';\n" +
        "   const failure=v.error?'<p class=\"mcs-error\"><strong>\u041d\u0435 \u0443\u0434\u0430\u043b\u043e\u0441\u044c \u043f\u0440\u043e\u0447\u0438\u0442\u0430\u0442\u044c \u0441\u043e\u0441\u0442\u0430\u0432 \u043f\u0430\u043f\u043a\u0438.</strong> '+esc(v.error)+'</p>':'';\n" +
        "   const table=list.length?'<table class=\"mcs-table\" aria-label=\"\u041e\u043f\u0435\u0440\u0430\u0446\u0438\u0438 \u0423\u041f '+esc(v.program)+'\"><colgroup><col style=\"width:8%\"><col style=\"width:42%\"><col style=\"width:21%\"><col style=\"width:29%\"></colgroup><thead><tr><th>\u2116</th><th>\u041e\u043f\u0435\u0440\u0430\u0446\u0438\u044f</th><th>MCS</th><th>\u041f\u0440\u043e\u0432\u0435\u0440\u043a\u0430</th></tr></thead><tbody>'+\n" +
        "    list.map(op=>{\n" +
        "      const g=op.group,cls=!g?'unknown':g===ref?'ref':'diff';\n" +
        "      const label=!g?'\u041d\u0435 \u043e\u043f\u0440\u0435\u0434\u0435\u043b\u0435\u043d\u0430':g===ref?'\u0414\u043b\u044f \u0441\u0440\u0430\u0432\u043d\u0435\u043d\u0438\u044f':ref?'\u041e\u0442\u043b\u0438\u0447\u0430\u0435\u0442\u0441\u044f \u043e\u0442 '+ref.label:'\u041f\u0440\u043e\u0432\u0435\u0440\u044c\u0442\u0435 MCS';\n" +
        "      return '<tr class=\"'+cls+'\"><td>'+op.no+'</td><td>'+esc(op.operation)+\n" +
        "        (op.reason?'<small>'+esc(op.reason)+'</small>':'')+'</td><td>'+esc(g?.label||'\u2014')+'</td><td><span>'+\n" +
        "        (g===ref&&g?'':svg(!g?'warn':'info'))+esc(label)+'</span></td></tr>'\n" +
        "    }).join('')+'</tbody></table>':'';\n" +
        "   return '<section class=\"mcs-section\">'+title+(chips?'<div class=\"mcs-counts\">'+chips+'</div>':'')+failure+note+split+table+'</section>'\n" +
        " }\n" +
        " gate='mcs';\n" +
        " dialog('gate','\u041f\u0440\u043e\u0432\u0435\u0440\u043a\u0430 MCS','',gateButtons(),true,'warn');\n" +
        " const d=$('modal'),body=d.querySelector('.inner');\n" +
        " d.classList.add('mcs-view');\n" +
        " body.insertAdjacentHTML('beforebegin',controls);\n" +
        " const filter=$('mcs-filter');\n" +
        " const draw=()=>{body.innerHTML=issues.map(v=>section(v,!!filter?.checked)).join('');body.scrollTop=0};\n" +
        " if(filter)filter.onchange=draw;\n" +
        " draw();\n" +
        " d.querySelector('[data-do=\"dismiss\"]').focus({preventScroll:true})\n" +
        "}\n" +
        "const gateButtons=()=>btn('dismiss','\u0412\u0435\u0440\u043d\u0443\u0442\u044c\u0441\u044f','','btn')+btn('continue','\u0412\u0441\u0451 \u0440\u0430\u0432\u043d\u043e \u043f\u0440\u043e\u0434\u043e\u043b\u0436\u0438\u0442\u044c','','btn danger');\n" +
        "\n" +
        "function receive(raw){\n" +
        " const pieces=raw.split('|'),cmd=pieces.shift(),a=pieces.map(unpack);\n" +
        " if(cmd==='wv'){wv.update(Number(a[0]));return}\n" +
        " if(cmd==='wvResult'){wv.result(a[0]==='0'||a[0]==='1'?Number(a[0]):null);return}\n" +
        " if(cmd==='ping'){send('pong');return}\n" +
        " if(cmd==='projectSaved')return;\n" +
        " if(cmd!=='machines'&&cmd!=='lost')pending=false;\n" +
        " switch(cmd){\n" +
        " case 'tree':\n" +
        "   nodes=[];programIds.clear();folded.clear();\n" +
        "   for(const [name,path,parent,end,ok,count] of rows(a,6)){\n" +
        "     if(name.toUpperCase()==='NONE')folded.add(nodes.length);\n" +
        "     nodes.push({name,path,parent:+parent,end:+end,ok:ok==='1',count:+count,level:+parent<0?0:nodes[+parent].level+1});\n" +
        "   }\n" +
        "   showPrograms();break;\n" +
        " case 'error':notice(a[0]);break;\n" +
        " case 'ok':break;\n" +
        " case 'selected':\n" +
        "   opMode=rows(a,3).map(([path,num,info])=>({path,num:num.slice(1),info}));selectedDialog();break;\n" +
        " case 'mcs':mcsReport(a);break;\n" +
        " case 'gate':\n" +
        "   gate='diameter';\n" +
        "   dialog('gate',a[0],'<b>'+esc(a[1])+'</b><div class=\"detail\">'+esc(a[2])+'</div>',gateButtons(),true,'warn');break;\n" +
        " case 'declined':break;\n" +
        " case 'catalog':dismiss(false);showCatalog(a);break;\n" +
        " case 'back':dismiss(false);showPrograms();break;\n" +
        " case 'output':dismiss(false);output(a);break;\n" +
        " case 'editor':editDialog(a);break;\n" +
        " case 'picked':\n" +
        "   if(a[1]&&modal==='editor'){\n" +
        "     const r=editor[edited];\n" +
        "     if(a[0]==='def')r.def=a[1];\n" +
        "     else{\n" +
        "       const old=r.path.split(/[\\\\/]/).pop().replace(/\\.tcl$/i,'');\n" +
        "       if(!r.name||r.name===old){\n" +
        "         let base=a[2]||'\u0421\u0442\u0430\u043d\u043a\u0438',name=base,k=2;\n" +
        "         while(editor.some(v=>v!==r&&lower(v.name)===lower(name)))name=base+'_'+k++;\n" +
        "         r.name=name\n" +
        "       }\n" +
        "       r.path=a[1];r.def=a[3];\n" +
        "     }\n" +
        "     drawEditor()\n" +
        "   }break;\n" +
        " case 'rootsSaved':dismiss(false);selected=null;targets=[];ongoing=true;drawMachines();break;\n" +
        " case 'machines':\n" +
        "   if(step!==2)break;\n" +
        "   ongoing=a[0]==='1';warn=a[1];targets=rows(a.slice(2),3).map(([name,path,flag])=>({name,path,off:flag==='1'}));\n" +
        "   if(selected?.kind==='machine'&&!targets.some(t=>t.path===selected.path&&!t.off))selected=null;\n" +
        "   drawMachines();break;\n" +
        " case 'lost':selected=null;targets=[];ongoing=true;drawMachines();break;\n" +
        " case 'folder':if(a[0]){out.last=a[0];choose('folder','\u0414\u0440\u0443\u0433\u0430\u044f \u043f\u0430\u043f\u043a\u0430',a[0])}break;\n" +
        " case 'drives':{\n" +
        "   const list=rows(a.slice(1),3).map(([details,ro,path],i)=>{\n" +
        "    const [title,...small]=details.split('\\n');\n" +
        "    return '<button data-do=\"usb:'+i+'\" class=\"item\" title=\"'+esc(path)+'\"'+disabled(ro==='1')+'><span class=\"ico\">'+svg('usb')+'</span><span class=\"grow\"><strong>'+esc(title)+'</strong><small>'+esc(small.join(' \u00b7 '))+'</small></span>'+svg('arrow')+'</button>'\n" +
        "   }).join('');\n" +
        "   dialog('drives','\u0412\u043d\u0435\u0448\u043d\u0438\u0439 \u043d\u043e\u0441\u0438\u0442\u0435\u043b\u044c',(list||hint('\u0412\u043d\u0435\u0448\u043d\u0438\u0435 \u043d\u043e\u0441\u0438\u0442\u0435\u043b\u0438 \u043d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d\u044b'))+(a[0]?'<div class=\"detail\">'+esc(a[0])+'</div>':'')+'<p class=\"desc\">\u0424\u0430\u0439\u043b\u044b \u043f\u043e\u043f\u0430\u0434\u0443\u0442 \u0432 \u043a\u043e\u0440\u0435\u043d\u044c \u0432\u044b\u0431\u0440\u0430\u043d\u043d\u043e\u0433\u043e \u0434\u0438\u0441\u043a\u0430 \u043f\u043e\u0441\u043b\u0435 \u043d\u0430\u0436\u0430\u0442\u0438\u044f \u00ab\u0412\u044b\u0432\u0435\u0441\u0442\u0438\u00bb.</p>',\n" +
        "    btn('drives','\u041e\u0431\u043d\u043e\u0432\u0438\u0442\u044c','refresh')+btn('dismiss','\u041e\u0442\u043c\u0435\u043d\u0430','','btn'),false,'usb');break\n" +
        " }\n" +
        " case 'usb':dismiss(false);choose('usb',a[0],a[1]);break;\n" +
        " }\n" +
        "}\n" +
        "function choose(kind,name,path){selected={kind,name,path};drawMachines()}\n" +
        "function handle(value){\n" +
        " const [cmd,param]=value.split(':'),i=+param;\n" +
        " if(cmd==='cancel'){send('cancel');return}\n" +
        " if(cmd==='ack'){$('alert').close();return}\n" +
        " if(pending)return;\n" +
        " switch(cmd){\n" +
        " case 'dismiss':dismiss();break;\n" +
        " case 'all':case 'none':programIds.clear();if(cmd==='all')nodes.forEach((n,i)=>{if(n.count)programIds.add(i)});drawTree();break;\n" +
        " case 'expand':case 'fold':\n" +
        "   if(param==null){folded.clear();if(cmd==='fold')nodes.forEach((n,i)=>{if(n.end>i+1)folded.add(i)})}\n" +
        "   else{if(folded.has(i))folded.delete(i);else folded.add(i)}\n" +
        "   drawTree(param==null?null:value);break;\n" +
        " case 'node':chooseBranch(i);break;\n" +
        " case 'continue':request('continue',gate);break;\n" +
        " case 'advance':\n" +
        "   if(step===0&&programIds.size)request('programs',...flags(),...programIds);\n" +
        "   else if(step===1)request('posts',...postMap);\n" +
        "   break;\n" +
        " case 'back':case 'selected':case 'edit':case 'reload':case 'ini':case 'drives':case 'browse':request(cmd);break;\n" +
        " case 'selectedGo':case 'nameSave':{\n" +
        "   const nums=all('[data-num]',$('modal')).map(n=>n.value);\n" +
        "   if(!validNumbers(nums))return;\n" +
        "   if(cmd==='selectedGo')request('selectedGo',...flags(),...nums);\n" +
        "   else{out.manual=nums;out.names=nums.slice();dismiss(false);drawActions()}\n" +
        "   break\n" +
        " }\n" +
        " case 'post':pick=i;postMap=jobs.map(()=>pick);drawPosts();document.querySelector('[data-do=\"'+value+'\"]')?.focus({preventScroll:true});break;\n" +
        " case 'split':splitDialog();break;\n" +
        " case 'map':{\n" +
        "   const indices=all('[data-map]').map(n=>+n.value);\n" +
        "   if(indices.includes(-1)){notice('\u0412\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u043f\u043e\u0441\u0442\u043f\u0440\u043e\u0446\u0435\u0441\u0441\u043e\u0440 \u0434\u043b\u044f \u043a\u0430\u0436\u0434\u043e\u0439 \u043f\u0440\u043e\u0433\u0440\u0430\u043c\u043c\u044b.');return}\n" +
        "   postMap=indices;pick=postMap.every(n=>n===postMap[0])?postMap[0]:-1;dismiss(false);drawPosts();break\n" +
        " }\n" +
        " case 'add':editor.push({id:'',name:'',path:'',def:''});edited=editor.length-1;drawEditor();$('editlist').lastElementChild.scrollIntoView({block:'nearest'});request('pick',editKind==='root'?'root':'tcl','');break;\n" +
        " case 'remove':editor.splice(edited,1);edited=Math.max(0,Math.min(edited,editor.length-1));drawEditor();break;\n" +
        " case 'row':edited=i;drawEditor();break;\n" +
        " case 'pick':request('pick',param,param==='def'?editor[edited].def:editor[edited].path);break;\n" +
        " case 'editSave':request('editSave',...editor.flatMap(r=>[r.id,r.name,r.path,r.def]));break;\n" +
        " case 'machine':if(!targets[i]?.off)choose('machine',targets[i].name,targets[i].path);break;\n" +
        " case 'usb':request('usb',i);break;\n" +
        " case 'last':choose('folder','\u0414\u0440\u0443\u0433\u0430\u044f \u043f\u0430\u043f\u043a\u0430',out.last);break;\n" +
        " case 'names':namesDialog();break;\n" +
        " case 'calls':case 'offsets':sorting(cmd);break;\n" +
        " case 'del':moves.splice(i,1);drawOrder();break;\n" +
        " case 'slot':if(!moves.includes(i))moves.push(i);drawOrder();break;\n" +
        " case 'up':move(i,i-1);break;case 'down':move(i,i+1);break;\n" +
        " case 'lastrow':move(i,moves.length-1);break;case 'first':move(i,0);break;\n" +
        " case 'disable':out[modal]=null;dismiss(false);drawActions();break;\n" +
        " case 'sortSave':\n" +
        "   if(modal==='calls'&&!checkCallNames(currentNames())){notice('\u0414\u043b\u044f \u0432\u044b\u0437\u043e\u0432\u043e\u0432 M98 \u043d\u0430\u0437\u043d\u0430\u0447\u044c\u0442\u0435 \u0440\u0430\u0437\u043d\u044b\u0435 \u043d\u043e\u043c\u0435\u0440\u0430 \u043e\u0442 O1 \u0434\u043e O9999.');return}\n" +
        "   out[modal]=moves.slice();dismiss(false);drawActions();break;\n" +
        " case 'submit':submit();break;\n" +
        " }\n" +
        "}\n" +
        "document.addEventListener('click',e=>{\n" +
        " const button=e.target.closest('button[data-do]');\n" +
        " if(button&&!button.disabled)handle(button.dataset.do)\n" +
        "});\n" +
        "document.addEventListener('input',e=>{\n" +
        " const t=e.target;\n" +
        " if(t.id==='query'){if(step===0)drawTree();else if(step===1)drawPosts();else drawMachines()}\n" +
        " if(t.dataset.num!==undefined)t.value=t.value.replace(/\\D/g,'').slice(0,8);\n" +
        " if(t.dataset.field){\n" +
        "   editor[edited][t.dataset.field]=t.value;\n" +
        "   if(t.dataset.field==='name')$('editlist').children[edited].firstElementChild.textContent=t.value||'\u0411\u0435\u0437 \u043d\u0430\u0437\u0432\u0430\u043d\u0438\u044f'\n" +
        " }\n" +
        " if(t.id==='size')out.size=t.value;\n" +
        "});\n" +
        "document.addEventListener('change',e=>{\n" +
        " const t=e.target;\n" +
        " if(['num','desc','z'].includes(t.id)){prefs[t.id]=t.checked;show('formats',prefs.desc)}\n" +
        " if(t.name==='format')prefs.full=t.value==='full';\n" +
        " if(t.id==='save'){out.save=t.checked;send('project',bit(out.save))}\n" +
        " if(t.id==='bin'){out.bin=t.checked;show('binSettings',out.bin);drawActions()}\n" +
        " if(t.id==='binMode'){out.mode=t.value;updateBin()}\n" +
        "});\n" +
        "document.addEventListener('keydown',e=>{\n" +
        " if($('wv-dialog').open)return;\n" +
        " if(e.key==='Escape'&&!$('modal').open&&!$('alert').open){\n" +
        "   e.preventDefault();if($('query').value){$('query').value='';$('query').dispatchEvent(new Event('input'))}else send('cancel')\n" +
        " }\n" +
        " if(e.ctrlKey&&e.key.toLowerCase()==='f'&&!$('modal').open&&!$('alert').open){e.preventDefault();$('query').focus();$('query').select()}\n" +
        " if(e.key==='Enter'&&e.target===$('query')&&step!==2&&!document.querySelector('[data-do=advance]')?.disabled){e.preventDefault();handle('advance')}\n" +
        " const target=e.target.closest('[data-do^=\"node:\"]');\n" +
        " if(target&&e.key.startsWith('Arrow')){\n" +
        "   e.preventDefault();const i=+target.dataset.do.split(':')[1],buttons=all('.pick:not(:disabled)'),n=buttons.indexOf(target);\n" +
        "   if(e.key==='ArrowUp'||e.key==='ArrowDown')buttons[n+(e.key==='ArrowUp'?-1:1)]?.focus();\n" +
        "   else if(nodes[i].end>i+1){if(e.key==='ArrowRight')folded.delete(i);else folded.add(i);drawTree(target.dataset.do)}\n" +
        " }\n" +
        "});\n" +
        "$('modal').addEventListener('dragstart',e=>{const r=e.target.closest('[data-sort]');if(!r)return;dragged=+r.dataset.sort;e.dataTransfer.setData('text/plain',String(dragged));e.dataTransfer.effectAllowed='move';r.classList.add('dragging')});\n" +
        "$('modal').addEventListener('dragover',e=>{const r=e.target.closest('[data-sort]');if(dragged<0||!r)return;e.preventDefault();all('.dragover').forEach(n=>n.classList.remove('dragover'));r.classList.add('dragover')});\n" +
        "$('modal').addEventListener('drop',e=>{e.preventDefault();const r=e.target.closest('[data-sort]');if(dragged>=0&&r)move(dragged,+r.dataset.sort);dragged=-1});\n" +
        "document.addEventListener('dragend',()=>{dragged=-1;all('.dragover,.dragging').forEach(n=>n.classList.remove('dragging','dragover'))});\n" +
        "document.addEventListener('drop',e=>e.preventDefault());\n" +
        "$('bar').addEventListener('pointerdown',e=>{if(e.button===0&&!e.target.closest('button')){e.preventDefault();port.postMessage('drag|0')}});\n" +
        "['w','e','n','nw','ne','s','sw','se'].forEach((dir,i)=>{\n" +
        " let grip=document.createElement('div');grip.className='grip '+dir;grip.style.cursor=dir+'-resize';\n" +
        " grip.onpointerdown=e=>{if(!e.button){e.preventDefault();port.postMessage('drag|'+(i+1))}};document.body.appendChild(grip)\n" +
        "});\n" +
        "all('[data-icon]').forEach(n=>n.innerHTML=svg(n.dataset.icon));\n" +
        "port.addEventListener('message',e=>{try{receive(e.data)}catch(ex){fail(ex)}});\n" +
        "send('ready');\n" +
        "\n" +
        "\n" +
        "</script></body></html>\n";
}


#endif

// This feature rewrites only an existing staged NC file; it creates no sidecars.
internal static class ProgramCallChain
{
    internal static int[] Identity(int count)
    {
        int[] result = new int[count];
        for (int i = 0; i < count; i++) result[i] = i;
        return result;
    }

    internal static void ValidateOrder(int[] order, int count)
    {
        if (order == null || order.Length != count || count < 2)
            throw new ArgumentException("\u0414\u043B\u044F \u0446\u0435\u043F\u043E\u0447\u043A\u0438 \u0432\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u043D\u0435 \u043C\u0435\u043D\u0435\u0435 \u0434\u0432\u0443\u0445 \u0423\u041F.");
        bool[] seen = new bool[count];
        foreach (int index in order)
        {
            if (index < 0 || index >= count || seen[index])
                throw new ArgumentException("\u041F\u043E\u0440\u044F\u0434\u043E\u043A \u0432\u044B\u0437\u043E\u0432\u043E\u0432 \u0434\u043E\u043B\u0436\u0435\u043D \u0441\u043E\u0434\u0435\u0440\u0436\u0430\u0442\u044C \u043A\u0430\u0436\u0434\u0443\u044E \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u0443\u044E \u0423\u041F \u0440\u043E\u0432\u043D\u043E \u043E\u0434\u0438\u043D \u0440\u0430\u0437.");
            seen[index] = true;
        }
    }

    internal static void Move(List<int> order, int from, int to)
    {
        if (from < 0 || from >= order.Count || to < 0 || to >= order.Count || from == to) return;
        int value = order[from]; order.RemoveAt(from); order.Insert(to, value);
    }

    private static uint Number(string name)
    {
        string normalized;
        try { normalized = ProgramNames.Normalize(name); }
        catch (ArgumentException ex)
        {
            throw new ArgumentException("\u0414\u043B\u044F \u0446\u0435\u043F\u043E\u0447\u043A\u0438 \u043D\u0443\u0436\u043D\u044B \u0447\u0438\u0441\u043B\u043E\u0432\u044B\u0435 \u043D\u043E\u043C\u0435\u0440\u0430 \u0423\u041F: O1, O2 \u0438 \u0442. \u0434. \u0412\u043A\u043B\u044E\u0447\u0438\u0442\u0435 \u00AB\u041D\u0430\u0437\u043D\u0430\u0447\u0438\u0442\u044C \u0438\u043C\u044F \u0423\u041F\u00BB \u0438 \u0437\u0430\u0434\u0430\u0439\u0442\u0435 \u043D\u043E\u043C\u0435\u0440\u0430.\n" + ex.Message, ex);
        }
        uint number = UInt32.Parse(normalized.Substring(1), CultureInfo.InvariantCulture);
        // Longer P words can encode repeat counts on a four-digit FANUC control.
        // Do not guess the machine's optional extended-program-number format.
        if (number > 9999)
            throw new ArgumentException("\u0412 \u0446\u0435\u043F\u043E\u0447\u043A\u0435 M98 P \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u044E\u0442\u0441\u044F \u043D\u043E\u043C\u0435\u0440\u0430 O1\u2013O9999. \u0424\u043E\u0440\u043C\u0430\u0442 \u0432\u044B\u0437\u043E\u0432\u0430 5\u20138-\u0437\u043D\u0430\u0447\u043D\u044B\u0445 \u043D\u043E\u043C\u0435\u0440\u043E\u0432 \u0437\u0430\u0432\u0438\u0441\u0438\u0442 \u043E\u0442 \u0441\u0442\u043E\u0439\u043A\u0438 \u0438 \u0442\u0440\u0435\u0431\u0443\u0435\u0442 \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u043E\u0439 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0438.");
        return number;
    }

    internal static string[][] Targets(string[] names, int[] order)
    {
        if (order == null) return null;
        ValidateOrder(order, names.Length);
        uint[] numbers = new uint[names.Length];
        HashSet<uint> unique = new HashSet<uint>();
        for (int i = 0; i < names.Length; i++)
        {
            numbers[i] = Number(names[i]);
            if (!unique.Add(numbers[i]))
                throw new ArgumentException("\u0412 \u0446\u0435\u043F\u043E\u0447\u043A\u0435 \u043F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F O-\u043D\u043E\u043C\u0435\u0440: " + names[i] + ". \u0412\u0435\u0434\u0443\u0449\u0438\u0435 \u043D\u0443\u043B\u0438 \u043D\u0435 \u0434\u0435\u043B\u0430\u044E\u0442 \u043D\u043E\u043C\u0435\u0440 \u0434\u0440\u0443\u0433\u0438\u043C.");
        }
        string[][] result = new string[names.Length][];
        for (int i = 0; i < result.Length; i++) result[i] = new string[0];
        string[] calls = new string[order.Length - 1];
        for (int i = 1; i < order.Length; i++)
            calls[i - 1] = numbers[order[i]].ToString(CultureInfo.InvariantCulture);
        result[order[0]] = calls;
        // Nonempty = main program with all calls; empty = subprogram ending M99.
        // A null outer plan means the feature is disabled.
        return result;
    }

    internal static string Describe(string[] names, int[] order)
    {
        if (order == null) return "\u0412\u044B\u0437\u043E\u0432\u044B M98 \u0432\u044B\u043A\u043B\u044E\u0447\u0435\u043D\u044B";
        ValidateOrder(order, names.Length);
        List<string> labels = new List<string>();
        for (int i = 1; i < order.Length; i++) labels.Add(names[order[i]]);
        return "\u0413\u043B\u0430\u0432\u043D\u0430\u044F: " + names[order[0]] + "; \u0432\u044B\u0437\u043E\u0432\u044B \u043F\u043E \u043F\u043E\u0440\u044F\u0434\u043A\u0443: " + String.Join(", ", labels.ToArray());
    }

    internal static void Apply(string path, string ownName, string[] targetDigits)
    {
        if (targetDigits == null) return;
        if (new FileInfo(path).Length > 512L * 1024 * 1024)
            throw new IOException("\u0423\u041F \u043F\u0440\u0435\u0432\u044B\u0448\u0430\u0435\u0442 512 \u041C\u0411. \u0414\u043E\u0431\u0430\u0432\u043B\u0435\u043D\u0438\u0435 \u0432\u044B\u0437\u043E\u0432\u0430 M98 \u043E\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D\u043E.");
        byte[] raw = File.ReadAllBytes(path);
        byte[] changed = Rewrite(raw, ownName, targetDigits);
        if (!Object.ReferenceEquals(raw, changed)) File.WriteAllBytes(path, changed);
    }

    private sealed class Block
    {
        internal string Code;
        internal int Start, TokenStart;
    }

    private static IOException Error(string name, string detail)
    {
        return new IOException("\u0426\u0435\u043F\u043E\u0447\u043A\u0430 \u0432\u044B\u0437\u043E\u0432\u043E\u0432, " + name + ": " + detail + "\n\u0412\u044B\u0432\u043E\u0434 \u043F\u0430\u043A\u0435\u0442\u0430 \u043E\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D \u0434\u043E \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u044F \u0423\u041F.");
    }

    internal static byte[] Rewrite(byte[] raw, string ownName, string[] targetDigits)
    {
        if (targetDigits == null) return raw;
        uint own = Number(ownName);
        uint[] targets = new uint[targetDigits.Length];
        HashSet<uint> unique = new HashSet<uint>();
        for (int i = 0; i < targetDigits.Length; i++)
        {
            targets[i] = Number("O" + targetDigits[i]);
            if (targets[i] == own) throw Error(ownName, "\u0432\u044B\u0437\u043E\u0432 \u0441\u0430\u043C\u043E\u0439 \u0441\u0435\u0431\u044F \u0437\u0430\u043F\u0440\u0435\u0449\u0451\u043D.");
            if (!unique.Add(targets[i])) throw Error(ownName, "\u043F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F \u043D\u043E\u043C\u0435\u0440 \u0432\u044B\u0437\u044B\u0432\u0430\u0435\u043C\u043E\u0439 \u0423\u041F.");
        }
        bool main = targets.Length > 0;
        if (raw == null || raw.Length == 0) throw Error(ownName, "\u043F\u0443\u0441\u0442\u0430\u044F \u0423\u041F.");
        if (raw.Length >= 2 && ((raw[0] == 0xff && raw[1] == 0xfe) || (raw[0] == 0xfe && raw[1] == 0xff)))
            throw Error(ownName, "UTF-16 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F. \u041D\u0443\u0436\u043D\u0430 ASCII/UTF-8/\u043E\u0434\u043D\u043E\u0431\u0430\u0439\u0442\u043E\u0432\u0430\u044F \u0423\u041F.");
        int offset = raw.Length >= 3 && raw[0] == 0xef && raw[1] == 0xbb && raw[2] == 0xbf ? 3 : 0;
        string text = Encoding.ASCII.GetString(raw, offset, raw.Length - offset);
        if (text.IndexOf('\0') >= 0) throw Error(ownName, "\u043D\u0443\u043B\u0435\u0432\u044B\u0435 \u0431\u0430\u0439\u0442\u044B \u0438\u043B\u0438 \u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u0430\u044F \u043A\u043E\u0434\u0438\u0440\u043E\u0432\u043A\u0430.");
        char[] visible = text.ToCharArray();
        int depth = 0; bool lineComment = false;
        for (int i = 0; i < visible.Length; i++)
        {
            char c = text[i];
            if (c == '\r' || c == '\n') { lineComment = false; continue; }
            if (lineComment) { visible[i] = ' '; continue; }
            if (c == '(') { depth++; visible[i] = ' '; continue; }
            if (c == ')')
            {
                if (depth == 0) throw Error(ownName, "\u043B\u0438\u0448\u043D\u044F\u044F \u0437\u0430\u043A\u0440\u044B\u0432\u0430\u044E\u0449\u0430\u044F \u0441\u043A\u043E\u0431\u043A\u0430 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u044F.");
                depth--; visible[i] = ' '; continue;
            }
            if (depth > 0) { visible[i] = ' '; continue; }
            // A trailing semicolon/EOB and its annotation never count as NC words.
            if (c == ';') { lineComment = true; visible[i] = ' '; }
        }
        if (depth != 0) throw Error(ownName, "\u043D\u0435\u0437\u0430\u043A\u0440\u044B\u0442\u044B\u0439 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0439.");
        string codeText = new string(visible);
        List<Block> blocks = new List<Block>();
        bool closed = false, openingPercent = false;
        string newline = null;
        for (int start = 0; start < text.Length; )
        {
            int end = start;
            while (end < text.Length && text[end] != '\r' && text[end] != '\n') end++;
            int next = end;
            if (next < text.Length)
            {
                if (text[next++] == '\r' && next < text.Length && text[next] == '\n') next++;
                if (newline == null) newline = text.Substring(end, next - end);
            }
            string line = codeText.Substring(start, end - start);
            string code = line.Trim();
            if (code.Length > 0)
            {
                if (code == "%")
                {
                    if (closed || (blocks.Count == 0 && openingPercent)) throw Error(ownName, "\u043B\u0438\u0448\u043D\u0438\u0439 \u0440\u0430\u0437\u0434\u0435\u043B\u0438\u0442\u0435\u043B\u044C %.");
                    if (blocks.Count == 0) openingPercent = true; else closed = true;
                }
                else
                {
                    if (closed || code.IndexOf('%') >= 0) throw Error(ownName, "\u043A\u043E\u0434 \u043F\u043E\u0441\u043B\u0435 \u0437\u0430\u043A\u0440\u044B\u0432\u0430\u044E\u0449\u0435\u0433\u043E % \u0438\u043B\u0438 \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u0423\u041F \u0432 \u0444\u0430\u0439\u043B\u0435.");
                    int first = 0; while (first < line.Length && Char.IsWhiteSpace(line[first])) first++;
                    Block block = new Block(); block.Start = start; block.TokenStart = start + first; block.Code = code;
                    blocks.Add(block);
                }
            }
            start = next;
        }
        // A footer such as N13 (TOTAL MACHINING TIME ...) has no NC command.
        // Exclude only trailing sequence-only entries from end detection.
        // Their original bytes and comments remain in the output unchanged.
        while (blocks.Count > 1 && Regex.IsMatch(blocks[blocks.Count - 1].Code, @"^N[0-9]+$", RegexOptions.IgnoreCase))
            blocks.RemoveAt(blocks.Count - 1);
        if (blocks.Count < 2) throw Error(ownName, "\u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D\u044B \u0437\u0430\u0433\u043E\u043B\u043E\u0432\u043E\u043A \u0438 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u0435 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u044B.");
        Match header = Regex.Match(blocks[0].Code, @"^O([0-9]{1,8})$", RegexOptions.IgnoreCase);
        if (!header.Success || UInt32.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture) != own)
            throw Error(ownName, "O-\u043D\u043E\u043C\u0435\u0440 \u0432\u043D\u0443\u0442\u0440\u0438 \u0444\u0430\u0439\u043B\u0430 \u043D\u0435 \u0441\u043E\u0432\u043F\u0430\u0434\u0430\u0435\u0442 \u0441 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u043C \u043D\u043E\u043C\u0435\u0440\u043E\u043C. \u0412\u043A\u043B\u044E\u0447\u0438\u0442\u0435 \u00AB\u041D\u0430\u0437\u043D\u0430\u0447\u0438\u0442\u044C \u0438\u043C\u044F \u0423\u041F\u00BB \u0438\u043B\u0438 \u0438\u0441\u043F\u0440\u0430\u0432\u044C\u0442\u0435 \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440.");
        for (int i = 1; i < blocks.Count; i++)
        {
            if (Regex.IsMatch(blocks[i].Code, @"^O[0-9]", RegexOptions.IgnoreCase))
                throw Error(ownName, "\u0432 \u0444\u0430\u0439\u043B\u0435 \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C.");
            if (i + 1 < blocks.Count && Regex.IsMatch(blocks[i].Code, @"(?<![A-Z_])M[ \t]*0*(?:30|2|99)(?![0-9.])", RegexOptions.IgnoreCase))
                throw Error(ownName, "\u043A\u043E\u043C\u0430\u043D\u0434\u0430 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u044F \u0432\u0441\u0442\u0440\u0435\u0447\u0430\u0435\u0442\u0441\u044F \u0434\u043E \u043A\u043E\u043D\u0446\u0430 \u0444\u0430\u0439\u043B\u0430. \u041C\u0435\u0441\u0442\u043E \u0432\u044B\u0437\u043E\u0432\u0430 \u043D\u0435\u043E\u0434\u043D\u043E\u0437\u043D\u0430\u0447\u043D\u043E.");
        }
        Block last = blocks[blocks.Count - 1];
        Match ending = Regex.Match(last.Code, @"^(?:N[0-9]+[ \t]*)?M[ \t]*(?<digits>0*(?:30|2|99))[ \t]*$", RegexOptions.IgnoreCase);
        if (!ending.Success)
            throw Error(ownName, "\u043E\u0436\u0438\u0434\u0430\u0435\u0442\u0441\u044F \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u0439 \u043F\u043E\u0441\u043B\u0435\u0434\u043D\u0438\u0439 \u043A\u0430\u0434\u0440 M30, M02 \u0438\u043B\u0438 M99 \u0431\u0435\u0437 \u0434\u0440\u0443\u0433\u0438\u0445 \u043A\u043E\u043C\u0430\u043D\u0434 \u0438 \u0443\u0441\u043B\u043E\u0432\u043D\u043E\u0433\u043E \u043F\u0440\u043E\u043F\u0443\u0441\u043A\u0430.");

        // Recognize a complete existing call list, including numbered comments
        // between its blocks. Never duplicate, silently reorder or delete it.
        List<uint> existing = new List<uint>();
        for (int i = blocks.Count - 2; i > 0; i--)
        {
            string code = blocks[i].Code;
            if (Regex.IsMatch(code, @"^N[0-9]+$", RegexOptions.IgnoreCase)) continue;
            if (!Regex.IsMatch(code, @"(?<![A-Z_])M[ \t]*0*98(?![0-9.])", RegexOptions.IgnoreCase)) break;
            Match call = Regex.Match(code, @"^(?:N[0-9]+[ \t]*)?M[ \t]*0*98[ \t]*P[ \t]*([0-9]{1,8})(?:[ \t]*L[ \t]*0*1)?[ \t]*$", RegexOptions.IgnoreCase);
            if (!call.Success)
                throw Error(ownName, "\u043F\u0435\u0440\u0435\u0434 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u0435\u043C \u0443\u0436\u0435 \u0435\u0441\u0442\u044C \u0441\u043B\u043E\u0436\u043D\u044B\u0439 \u0432\u044B\u0437\u043E\u0432 M98. \u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0435\u0433\u043E \u043F\u0435\u0440\u0435\u0434 \u0432\u044B\u0432\u043E\u0434\u043E\u043C.");
            existing.Add(UInt32.Parse(call.Groups[1].Value, CultureInfo.InvariantCulture));
        }
        existing.Reverse();
        if (existing.Count > 0)
        {
            bool same = existing.Count == targets.Length;
            for (int i = 0; same && i < existing.Count; i++) same = existing[i] == targets[i];
            if (!same)
                throw Error(ownName, "\u043F\u0435\u0440\u0435\u0434 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u0435\u043C \u0443\u0436\u0435 \u0435\u0441\u0442\u044C \u0432\u044B\u0437\u043E\u0432\u044B M98, \u043D\u0435 \u0441\u043E\u0432\u043F\u0430\u0434\u0430\u044E\u0449\u0438\u0435 \u0441 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u043C \u043F\u043E\u0440\u044F\u0434\u043A\u043E\u043C. \u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0438\u0445 \u043F\u0435\u0440\u0435\u0434 \u0432\u044B\u0432\u043E\u0434\u043E\u043C.");
        }
        if (newline == null) newline = "\r\n";
        int at = last.Start;
        bool commentPrefix = text.Substring(last.Start, last.TokenStart - last.Start).Trim().Length > 0;
        if (commentPrefix) at = last.TokenStart;
        StringBuilder calls = new StringBuilder();
        if (main && existing.Count == 0)
        {
            if (commentPrefix) calls.Append(newline);
            foreach (uint target in targets)
                calls.Append("M98 P").Append(target.ToString(CultureInfo.InvariantCulture)).Append(newline);
        }
        byte[] added = Encoding.ASCII.GetBytes(calls.ToString());
        System.Text.RegularExpressions.Group digits = ending.Groups["digits"];
        string desiredEnd = main ? "30" : "99";
        bool sameEnd = digits.Value.TrimStart('0') == desiredEnd;
        if (added.Length == 0 && sameEnd) return raw;
        byte[] endBytes = Encoding.ASCII.GetBytes(sameEnd ? digits.Value : desiredEnd);
        // Edit only the numeric part of the final M word: keep its N label,
        // whitespace, comments, encoding, line endings and post footer intact.
        int rawAt = offset + at;
        int endAt = offset + last.TokenStart + digits.Index;
        byte[] result = new byte[checked(raw.Length + added.Length + endBytes.Length - digits.Length)];
        Buffer.BlockCopy(raw, 0, result, 0, rawAt);
        Buffer.BlockCopy(added, 0, result, rawAt, added.Length);
        Buffer.BlockCopy(raw, rawAt, result, rawAt + added.Length, endAt - rawAt);
        Buffer.BlockCopy(endBytes, 0, result, endAt + added.Length, endBytes.Length);
        Buffer.BlockCopy(raw, endAt + digits.Length, result, endAt + added.Length + endBytes.Length, raw.Length - endAt - digits.Length);
        return result;
    }
}


internal sealed class WorkOffsetRules
{
    internal string Profile = "Auto";
    internal decimal? G53Z;
    internal string Post = "";

    internal static WorkOffsetRules FromPost(PostDefinition post)
    {
        WorkOffsetRules rules = new WorkOffsetRules();
        if (post == null) return rules;
        rules.Profile = Normalize(post.WorkOffsetProfile);
        rules.G53Z = post.WorkOffsetG53Z;
        rules.Post = post.Name + "\r\nTCL: " + post.EventFile + "\r\nDEF: " + post.DefinitionFile;
        if (rules.Profile == "ISO_G53" && !rules.G53Z.HasValue)
            throw new ArgumentException("\u0414\u043B\u044F WorkOffsetProfile=ISO_G53 \u0437\u0430\u0434\u0430\u0439\u0442\u0435 WorkOffsetG53Z \u2014 \u043F\u0440\u043E\u0432\u0435\u0440\u0435\u043D\u043D\u0443\u044E \u0432\u044B\u0441\u043E\u0442\u0443 \u043E\u0442\u0432\u043E\u0434\u0430 \u0432 \u043C\u0430\u0448\u0438\u043D\u043D\u044B\u0445 \u043A\u043E\u043E\u0440\u0434\u0438\u043D\u0430\u0442\u0430\u0445 \u0438 \u0435\u0434\u0438\u043D\u0438\u0446\u0430\u0445 \u0423\u041F.");
        if (rules.Profile == "ISO_G28" && rules.G53Z.HasValue)
            throw new ArgumentException("WorkOffsetG53Z \u0438\u0441\u043F\u043E\u043B\u044C\u0437\u0443\u0435\u0442\u0441\u044F \u0441 Auto \u0438\u043B\u0438 ISO_G53.");
        return rules;
    }
    internal static string Normalize(string value)
    {
        foreach (string known in new string[] { "Auto", "ISO_G28", "ISO_G53" })
            if (String.Equals(value, known, StringComparison.OrdinalIgnoreCase)) return known;
        throw new ArgumentException("WorkOffsetProfile: Auto, ISO_G28 \u0438\u043B\u0438 ISO_G53.");
    }
    internal string Describe()
    {
        return "\u041F\u0440\u043E\u0444\u0438\u043B\u044C \u043F\u0440\u0438\u0432\u044F\u0437\u043E\u043A: " + Profile + (G53Z.HasValue ? "; G53 Z=" + G53Z.Value.ToString(CultureInfo.InvariantCulture) : "") +
            (Post.Length > 0 ? "\r\n\u041F\u043E\u0441\u0442: " + Post : "");
    }
}

// Context is held in memory only. No NC file, report or log is created for errors.
internal sealed class WorkOffsetException : IOException
{
    internal readonly int SourceLine;
    private string context = "";
    internal WorkOffsetException(string name, int line, string reason)
        : base("\u041E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u0430 \u043F\u043E \u043F\u0440\u0438\u0432\u044F\u0437\u043A\u0430\u043C, " + name + (line > 0 ? ", \u0441\u0442\u0440\u043E\u043A\u0430 " + line : "") + ": " + reason)
    { SourceLine = line; }
    public override string Message { get { return base.Message + context; } }
    internal void AddContext(byte[] raw, int[] offsets, WorkOffsetRules rules)
    {
        if (context.Length > 0) return;
        StringBuilder result = new StringBuilder("\r\n\r\n" + rules.Describe() + "\r\n");
        result.Append(WorkOffsetPrograms.Describe(offsets));
        if (raw != null && raw.Length > 0 && SourceLine > 0)
        {
            // Decode only a few nearby lines, never a second full-size NC string.
            int start = raw.Length >= 3 && raw[0] == 239 && raw[1] == 187 && raw[2] == 191 ? 3 : 0;
            int number = 1;
            result.Append("\r\n\r\n\u0418\u0441\u0445\u043E\u0434\u043D\u0430\u044F \u0423\u041F (\u0434\u043E \u043F\u0440\u0435\u043E\u0431\u0440\u0430\u0437\u043E\u0432\u0430\u043D\u0438\u044F):");
            while (start < raw.Length && number <= SourceLine + 2)
            {
                int end = start;
                while (end < raw.Length && raw[end] != 13 && raw[end] != 10) end++;
                if (number >= Math.Max(1, SourceLine - 2))
                {
                    int length = Math.Min(400, end - start);
                    string line;
                    try { line = new UTF8Encoding(false, true).GetString(raw, start, length); }
                    catch (DecoderFallbackException)
                    {
                        try { line = Encoding.GetEncoding(1251).GetString(raw, start, length); }
                        catch { line = Encoding.GetEncoding(28591).GetString(raw, start, length); }
                    }
                    result.Append("\r\n").Append(number == SourceLine ? "> " : "  ").Append(number).Append(": ");
                    foreach (char c in line) result.Append(Char.IsControl(c) && c != '\t' ? '?' : c);
                    if (end - start > length) result.Append(" \u2026");
                }
                start = end;
                if (start < raw.Length && raw[start++] == 13 && start < raw.Length && raw[start] == 10) start++;
                number++;
            }
        }
        result.Append("\r\n\r\n\u041F\u0430\u043A\u0435\u0442 \u043E\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D \u0434\u043E \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u044F \u0423\u041F. \u0414\u043B\u044F \u0440\u0430\u0437\u0431\u043E\u0440\u0430 \u0441\u043B\u0443\u0447\u0430\u044F \u0441\u043A\u043E\u043F\u0438\u0440\u0443\u0439\u0442\u0435 \u0434\u0430\u043D\u043D\u044B\u0435 \u043E\u0448\u0438\u0431\u043A\u0438 \u0438 \u043F\u0440\u0438\u043B\u043E\u0436\u0438\u0442\u0435 \u0438\u0441\u0445\u043E\u0434\u043D\u0443\u044E \u0423\u041F, \u0432\u044B\u0432\u0435\u0434\u0435\u043D\u043D\u0443\u044E \u0431\u0435\u0437 \u043E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u0438 \u043F\u043E \u043F\u0440\u0438\u0432\u044F\u0437\u043A\u0430\u043C \u0438 \u0432\u044B\u0437\u043E\u0432\u043E\u0432 \u043F\u043E\u0434\u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C, \u0430 \u0442\u0430\u043A\u0436\u0435 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0435 \u0441\u0442\u043E\u0439\u043A\u0438.");
        context = result.ToString();
    }
}

// Repeats complete, consecutive tool sections in memory; no new files or NX edits.
// Deliberately accepts only explicit three-axis ISO milling, not arbitrary macros.
internal static class WorkOffsetPrograms
{
    internal static void Validate(int[] offsets)
    {
        if (offsets == null) return;
        if (offsets.Length < 1 || offsets.Length > 6)
            throw new ArgumentException("\u0414\u043E\u0431\u0430\u0432\u044C\u0442\u0435 \u043E\u0442 \u043E\u0434\u043D\u043E\u0439 \u0434\u043E \u0448\u0435\u0441\u0442\u0438 \u043F\u0440\u0438\u0432\u044F\u0437\u043E\u043A: 1\u20136 (G54\u2013G59).");
        HashSet<int> unique = new HashSet<int>();
        foreach (int offset in offsets)
            if (offset < 1 || offset > 6 || !unique.Add(offset))
                throw new ArgumentException("\u041F\u0440\u0438\u0432\u044F\u0437\u043A\u0438 \u0434\u043E\u043B\u0436\u043D\u044B \u0431\u044B\u0442\u044C \u0440\u0430\u0437\u043D\u044B\u043C\u0438: 1\u20136 (G54\u2013G59).");
    }

    internal static string Describe(int[] offsets)
    {
        if (offsets == null) return "\u041E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u0430 \u043F\u043E \u043F\u0440\u0438\u0432\u044F\u0437\u043A\u0430\u043C \u0432\u044B\u043A\u043B\u044E\u0447\u0435\u043D\u0430";
        Validate(offsets);
        List<string> names = new List<string>();
        foreach (int offset in offsets) names.Add(offset + " (G" + (53 + offset) + ")");
        return "\u041A\u0430\u0436\u0434\u044B\u0439 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442: " + String.Join(" \u2192 ", names.ToArray());
    }

    internal static void Apply(string path, string name, int[] offsets)
    { Apply(path, name, offsets, null); }

    internal static void Apply(string path, string name, int[] offsets, PostDefinition post)
    {
        if (offsets == null) return;
        Validate(offsets);
        WorkOffsetRules rules = WorkOffsetRules.FromPost(post);
        if (new FileInfo(path).Length > 512L * 1024 * 1024)
            throw Error(name, 0, "\u0440\u0430\u0437\u043C\u0435\u0440 \u0423\u041F \u043F\u0440\u0435\u0432\u044B\u0448\u0430\u0435\u0442 512 \u041C\u0411.");
        byte[] raw = File.ReadAllBytes(path);
        byte[] result = Rewrite(raw, name, offsets, rules);
        if (!Object.ReferenceEquals(raw, result)) File.WriteAllBytes(path, result);
    }

    private sealed class Word
    {
        internal char Letter;
        internal decimal Value;
        internal int Start, Length;
    }
    private sealed class Line
    {
        internal int Start, End, Number;
        internal bool Optional, Percent;
        internal readonly List<Word> Words = new List<Word>();
        internal bool Has(char letter) { foreach (Word w in Words) if (w.Letter == letter) return true; return false; }
        internal bool Has(char letter, decimal value)
        { foreach (Word w in Words) if (w.Letter == letter && w.Value == value) return true; return false; }
        internal decimal Value(char letter)
        { foreach (Word w in Words) if (w.Letter == letter) return w.Value; return -1; }
        internal bool Axes { get { return Has('X') || Has('Y') || Has('Z'); } }
        internal bool Empty { get { foreach (Word w in Words) if (w.Letter != 'N') return false; return true; } }
    }
    private sealed class State
    {
        internal readonly Dictionary<string, decimal> Values = new Dictionary<string, decimal>();
        internal readonly HashSet<string> Written = new HashSet<string>();
        internal readonly Dictionary<string, decimal> Required = new Dictionary<string, decimal>();
        internal State Copy() { State s = new State(); foreach (KeyValuePair<string, decimal> v in Values) s.Values.Add(v.Key, v.Value); return s; }
        internal decimal Get(string key) { decimal v; return Values.TryGetValue(key, out v) ? v : -1000000000M; }
        internal void Set(string key, decimal value) { Values[key] = value; Written.Add(key); }
        internal decimal Read(string key)
        {
            decimal value = Get(key);
            if (!Written.Contains(key)) Required[key] = value;
            return value;
        }
        internal string Signature(params string[] keys)
        {
            StringBuilder b = new StringBuilder();
            foreach (string key in keys) b.Append(key).Append('=').Append(Read(key).ToString(CultureInfo.InvariantCulture)).Append(';');
            return b.ToString();
        }
    }
    private static WorkOffsetException Error(string name, int line, string reason)
    { return new WorkOffsetException(name, line, reason); }

    private static string GGroup(decimal g)
    {
        if (g == 0 || g == 1 || g == 2 || g == 3 || g == 73 || g == 74 || g == 76 || (g >= 80 && g <= 89)) return "motion";
        if (g == 90 || g == 91) return "distance";
        if (g == 17 || g == 18 || g == 19) return "plane";
        if (g == 20 || g == 21) return "units";
        if (g == 40 || g == 41 || g == 42) return "cutter";
        if (g == 43 || g == 49) return "length";
        if (g >= 54 && g <= 59) return "offset";
        if (g == 61 || g == 64) return "path";
        if (g == 94 || g == 95) return "feedmode";
        if (g == 98 || g == 99) return "return";
        return "";
    }
    private static bool Cycle(decimal g) { return g == 73 || g == 74 || g == 76 || (g >= 81 && g <= 89); }
    private static void Update(State s, Line line)
    {
        foreach (Word w in line.Words)
        {
            if (w.Letter == 'G') { string key = GGroup(w.Value); if (key.Length > 0 && !(w.Value == 80 &&
                (line.Has('G', 0) || line.Has('G', 1) || line.Has('G', 2) || line.Has('G', 3)))) s.Set(key, w.Value); }
            else if (w.Letter == 'M' && (w.Value == 3 || w.Value == 4 || w.Value == 5 || w.Value == 19)) s.Set("spindle", w.Value);
            else if (w.Letter == 'M' && (w.Value == 7 || w.Value == 8)) s.Set(w.Value == 7 ? "mist" : "flood", 1);
            else if (w.Letter == 'M' && w.Value == 9)
            {
                // Track only coolant circuits selected by this NC program.
                if (s.Values.ContainsKey("mist")) s.Set("mist", 0);
                if (s.Values.ContainsKey("flood")) s.Set("flood", 0);
            }
            else if ("FSHDRPQT".IndexOf(w.Letter) >= 0) s.Set(w.Letter.ToString(), w.Value);
        }
    }

    private static List<Line> Parse(string text, string name)
    {
        List<Line> lines = new List<Line>(); int number = 0;
        for (int start = text.Length > 0 && text[0] == '\u00EF' && text.Length >= 3 && text[1] == '\u00BB' && text[2] == '\u00BF' ? 3 : 0; start < text.Length; )
        {
            int end = start;
            while (end < text.Length && text[end] != '\r' && text[end] != '\n') end++;
            int next = end;
            if (next < text.Length && text[next++] == '\r' && next < text.Length && text[next] == '\n') next++;
            Line line = new Line(); line.Start = start; line.End = next; line.Number = ++number;
            char[] visible = text.Substring(start, end - start).ToCharArray(); int depth = 0; bool tail = false;
            for (int i = 0; i < visible.Length; i++)
            {
                char c = visible[i];
                if (tail) { visible[i] = ' '; continue; }
                if (c == '(') { depth++; visible[i] = ' '; }
                else if (c == ')') { if (depth == 0) throw Error(name, number, "\u043B\u0438\u0448\u043D\u044F\u044F \u0441\u043A\u043E\u0431\u043A\u0430 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u044F."); depth--; visible[i] = ' '; }
                else if (depth > 0) visible[i] = ' ';
                else if (c == ';') { tail = true; visible[i] = ' '; }
                else if (c > 127 || (c < 32 && c != '\t')) throw Error(name, number, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u0430\u044F \u043A\u043E\u0434\u0438\u0440\u043E\u0432\u043A\u0430 \u0438\u043B\u0438 \u0441\u0438\u043C\u0432\u043E\u043B \u0432\u043D\u0435 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u044F.");
            }
            if (depth != 0) throw Error(name, number, "\u043C\u043D\u043E\u0433\u043E\u0441\u0442\u0440\u043E\u0447\u043D\u044B\u0435 \u0438\u043B\u0438 \u043D\u0435\u0437\u0430\u043A\u0440\u044B\u0442\u044B\u0435 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0438 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u044E\u0442\u0441\u044F \u0432 \u044D\u0442\u043E\u043C \u0440\u0435\u0436\u0438\u043C\u0435.");
            string code = new string(visible);
            if (code.Trim() == "%") line.Percent = true;
            else
            {
                int p = 0; while (p < code.Length && Char.IsWhiteSpace(code[p])) p++;
                if (p < code.Length && code[p] == '/') { line.Optional = true; p++; }
                HashSet<char> letters = new HashSet<char>(); HashSet<string> groups = new HashSet<string>();
                while (p < code.Length)
                {
                    if (Char.IsWhiteSpace(code[p])) { p++; continue; }
                    Match m = Regex.Match(code.Substring(p), @"\A([A-Za-z])[ \t]*([+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))");
                    decimal value;
                    if (!m.Success || !Decimal.TryParse(m.Groups[2].Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
                        throw Error(name, number, "\u043E\u0436\u0438\u0434\u0430\u0435\u0442\u0441\u044F \u043E\u0431\u044B\u0447\u043D\u044B\u0439 \u0447\u0438\u0441\u043B\u043E\u0432\u043E\u0439 ISO-\u043A\u043E\u0434; \u043C\u0430\u043A\u0440\u043E\u0441\u044B, \u0432\u044B\u0440\u0430\u0436\u0435\u043D\u0438\u044F \u0438 \u043F\u0435\u0440\u0435\u0445\u043E\u0434\u044B \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u044E\u0442\u0441\u044F.");
                    char letter = Char.ToUpperInvariant(m.Groups[1].Value[0]);
                    if ("NGMOTHDFSPQRXYZIJK".IndexOf(letter) < 0 || (letter != 'G' && letter != 'M' && !letters.Add(letter)))
                        throw Error(name, number, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u043E\u0435 \u0438\u043B\u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u044F\u044E\u0449\u0435\u0435\u0441\u044F \u0441\u043B\u043E\u0432\u043E " + letter + ".");
                    if (letter == 'G')
                    {
                        string group = GGroup(value);
                        if (value != Decimal.Truncate(value) || (group.Length == 0 && value != 4 && value != 28 && value != 53))
                            throw Error(name, number, "G" + value + " \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F \u0434\u043B\u044F \u043F\u043E\u0432\u0442\u043E\u0440\u0435\u043D\u0438\u044F. \u0414\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u044B \u043E\u0431\u044B\u0447\u043D\u044B\u0435 3-\u043E\u0441\u0435\u0432\u044B\u0435 \u0423\u041F \u0441 G54\u2013G59.");
                        if (group.Length > 0 && !groups.Add(group) && !CancelWithMotion(line, value)) throw Error(name, number, "\u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E G-\u043A\u043E\u043C\u0430\u043D\u0434 \u043E\u0434\u043D\u043E\u0439 \u0433\u0440\u0443\u043F\u043F\u044B \u0432 \u043A\u0430\u0434\u0440\u0435.");
                    }
                    if (letter == 'M' && (value != Decimal.Truncate(value) ||
                        !(value == 0 || value == 1 || value == 2 || value == 3 || value == 4 || value == 5 || value == 6 || value == 7 || value == 8 || value == 9 || value == 19 || value == 29 || value == 30)))
                        throw Error(name, number, "M" + value + " \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F \u0434\u043B\u044F \u043F\u043E\u0432\u0442\u043E\u0440\u0435\u043D\u0438\u044F. \u0412\u044B\u0437\u043E\u0432\u044B \u043F\u043E\u0434\u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C \u0438\u0437 \u043C\u0435\u043D\u044E \u0434\u043E\u0431\u0430\u0432\u043B\u044F\u044E\u0442\u0441\u044F \u043F\u043E\u0441\u043B\u0435 \u043E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u0438 \u043F\u0440\u0438\u0432\u044F\u0437\u043E\u043A.");
                    if ("OTH DN".IndexOf(letter) >= 0 && (value != Decimal.Truncate(value) || value < 0))
                        throw Error(name, number, "\u043D\u0435\u0432\u0435\u0440\u043D\u044B\u0439 \u043D\u043E\u043C\u0435\u0440 " + letter + ".");
                    line.Words.Add(new Word { Letter = letter, Value = value, Start = start + p + m.Groups[2].Index, Length = m.Groups[2].Length });
                    p += m.Length;
                }
            }
            lines.Add(line); start = next;
        }
        return lines;
    }

    private static bool CancelWithMotion(Line line, decimal value)
    {
        // G80 + G00/G01/G02/G03 is cancellation plus explicit positioning.
        // Accept either word order, but never two movements or two cycles.
        int count = 0; decimal previous = -1;
        foreach (Word word in line.Words)
            if (word.Letter == 'G' && GGroup(word.Value) == "motion") { count++; previous = word.Value; }
        return count == 1 && ((value == 80 && previous >= 0 && previous <= 3) ||
            (previous == 80 && value >= 0 && value <= 3));
    }

    private static bool NeedsInitialFeedPerMinute(List<Line> lines)
    {
        // Some posts first emit G94 after a drilling cycle. Make this mode
        // explicit before cutting instead of comparing an unknown entry mode
        // with G94 on the next fixture. Never infer G94 in a program using G95,
        // or from a comment / optional G94 alone.
        bool declared = false;
        foreach (Line line in lines)
        {
            if (line.Has('G', 95)) return false;
            if (!line.Optional && line.Has('G', 94)) declared = true;
        }
        if (!declared) return false;
        foreach (bool skip in new bool[] { false, true })
        {
            State state = new State();
            foreach (Line line in lines)
            {
                if (skip && line.Optional) continue;
                Update(state, line);
                if (line.Has('G', 4) || line.Has('G', 28) || line.Has('G', 53)) continue;
                decimal motion = state.Get("motion");
                bool explicitCycle = false;
                foreach (Word w in line.Words)
                    if (w.Letter == 'G' && Cycle(w.Value)) explicitCycle = true;
                bool arc = (motion == 2 || motion == 3) && (line.Has('I') || line.Has('J') || line.Has('K'));
                bool feed = motion == 1 || motion == 2 || motion == 3 || Cycle(motion);
                if (feed && (line.Axes || explicitCycle || arc) && state.Get("feedmode") < 0) return true;
            }
        }
        return false;
    }

    private sealed class TracePass
    {
        internal readonly List<string> Movements = new List<string>();
        internal readonly List<int> Lines = new List<int>();
        internal Dictionary<string, decimal> Required;
        internal void Add(Line line, string signature) { Lines.Add(line.Number); Movements.Add(signature); }
    }

    private static bool Return(Line line, State state, WorkOffsetRules rules, string name, ref bool home)
    {
        if (!line.Has('G', 28) && !line.Has('G', 53)) return false;
        if (line.Has('G', 28) && line.Has('G', 53)) throw Error(name, line.Number, "G28 \u0438 G53 \u043D\u0435\u043B\u044C\u0437\u044F \u0441\u043E\u0432\u043C\u0435\u0449\u0430\u0442\u044C \u0432 \u043E\u0434\u043D\u043E\u043C \u043A\u0430\u0434\u0440\u0435.");
        if (!line.Axes) throw Error(name, line.Number, "\u0432\u043E\u0437\u0432\u0440\u0430\u0442 \u0434\u043E\u043B\u0436\u0435\u043D \u044F\u0432\u043D\u043E \u0437\u0430\u0434\u0430\u0432\u0430\u0442\u044C \u043E\u0441\u044C.");
        if (line.Has('Z') && (line.Has('X') || line.Has('Y')))
            throw Error(name, line.Number, "\u043E\u0442\u0432\u043E\u0434 Z \u0441\u043E\u0432\u043C\u0435\u0449\u0451\u043D \u0441 X/Y. \u041D\u0443\u0436\u0435\u043D \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u0439 \u043E\u0442\u0432\u043E\u0434 Z \u0434\u043E \u043F\u0435\u0440\u0435\u043C\u0435\u0449\u0435\u043D\u0438\u044F \u043C\u0435\u0436\u0434\u0443 \u043F\u0440\u0438\u0432\u044F\u0437\u043A\u0430\u043C\u0438.");
        if (line.Has('G', 28))
        {
            if (rules.Profile == "ISO_G53") throw Error(name, line.Number, "G28 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043F\u0440\u043E\u0444\u0438\u043B\u044E ISO_G53 \u044D\u0442\u043E\u0433\u043E \u043F\u043E\u0441\u0442\u0430.");
            if (state.Read("distance") != 91 ||
                (line.Has('X') && line.Value('X') != 0) || (line.Has('Y') && line.Value('Y') != 0) || (line.Has('Z') && line.Value('Z') != 0))
                throw Error(name, line.Number, "G28: \u043D\u0443\u0436\u043D\u044B G91 \u0438 \u043D\u0443\u043B\u0435\u0432\u044B\u0435 \u043F\u0440\u0438\u0440\u0430\u0449\u0435\u043D\u0438\u044F \u043E\u0441\u0435\u0439. \u0410\u0431\u0441\u043E\u043B\u044E\u0442\u043D\u0443\u044E \u043F\u0440\u043E\u043C\u0435\u0436\u0443\u0442\u043E\u0447\u043D\u0443\u044E \u0442\u043E\u0447\u043A\u0443 \u0441\u043A\u0440\u0438\u043F\u0442 \u043D\u0435 \u0438\u0437\u043C\u0435\u043D\u044F\u0435\u0442.");
        }
        else
        {
            if (rules.Profile == "ISO_G28") throw Error(name, line.Number, "G53 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043F\u0440\u043E\u0444\u0438\u043B\u044E ISO_G28 \u044D\u0442\u043E\u0433\u043E \u043F\u043E\u0441\u0442\u0430.");
            if (!rules.G53Z.HasValue)
                throw Error(name, line.Number, "\u043D\u0430\u0439\u0434\u0435\u043D G53. \u0417\u0430\u0434\u0430\u0439\u0442\u0435 WorkOffsetG53Z \u0432 \u0441\u0435\u043A\u0446\u0438\u0438 \u044D\u0442\u043E\u0433\u043E \u043F\u043E\u0441\u0442\u0430 \u0432 INI \u043F\u043E\u0441\u043B\u0435 \u043F\u0440\u043E\u0432\u0435\u0440\u043A\u0438 \u0432\u044B\u0441\u043E\u0442\u044B \u043E\u0442\u0432\u043E\u0434\u0430 \u043D\u0430 \u0441\u0442\u0430\u043D\u043A\u0435. Z0 \u0430\u0432\u0442\u043E\u043C\u0430\u0442\u0438\u0447\u0435\u0441\u043A\u0438 \u0431\u0435\u0437\u043E\u043F\u0430\u0441\u043D\u044B\u043C \u043D\u0435 \u0441\u0447\u0438\u0442\u0430\u0435\u0442\u0441\u044F.");
            if (state.Read("units") != 20 && state.Get("units") != 21)
                throw Error(name, line.Number, "G53: \u043F\u0435\u0440\u0435\u0434 \u043E\u0442\u0432\u043E\u0434\u043E\u043C \u0434\u043E\u043B\u0436\u043D\u044B \u0431\u044B\u0442\u044C \u044F\u0432\u043D\u043E \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0435\u043D\u044B \u0435\u0434\u0438\u043D\u0438\u0446\u044B G20/G21, \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u044E\u0449\u0438\u0435 WorkOffsetG53Z.");
            if (state.Read("distance") != 90 || state.Read("motion") != 0 || state.Read("length") != 49 || state.Read("cutter") != 40)
                throw Error(name, line.Number, "G53: \u0442\u0440\u0435\u0431\u0443\u044E\u0442\u0441\u044F \u0434\u0435\u0439\u0441\u0442\u0432\u0443\u044E\u0449\u0438\u0435 G90, G00, G40 \u0438 \u043E\u0442\u043C\u0435\u043D\u0451\u043D\u043D\u0430\u044F \u043A\u043E\u0440\u0440\u0435\u043A\u0446\u0438\u044F \u0434\u043B\u0438\u043D\u044B G49; \u043E\u043D\u0438 \u0434\u043E\u043B\u0436\u043D\u044B \u0431\u044B\u0442\u044C \u0437\u0430\u0434\u0430\u043D\u044B \u0438\u0441\u0445\u043E\u0434\u043D\u043E\u0439 \u0423\u041F.");
            if (line.Has('Z') && line.Value('Z') != rules.G53Z.Value)
                throw Error(name, line.Number, "G53 Z" + line.Value('Z').ToString(CultureInfo.InvariantCulture) + " \u043D\u0435 \u0441\u043E\u0432\u043F\u0430\u0434\u0430\u0435\u0442 \u0441 \u043F\u0440\u043E\u0432\u0435\u0440\u0435\u043D\u043D\u044B\u043C WorkOffsetG53Z=" + rules.G53Z.Value.ToString(CultureInfo.InvariantCulture) + ".");
        }
        if (!line.Has('Z') && !home)
            throw Error(name, line.Number, "\u0432\u043E\u0437\u0432\u0440\u0430\u0442 X/Y \u0432\u0441\u0442\u0440\u0435\u0442\u0438\u043B\u0441\u044F \u0434\u043E \u043F\u043E\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0451\u043D\u043D\u043E\u0433\u043E \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u043E\u0433\u043E \u043E\u0442\u0432\u043E\u0434\u0430 Z.");
        // This line is executed in the current trace. The separate block-delete
        // trace proves clearance when all optional lines are skipped as well.
        if (line.Has('Z')) home = true;
        return true;
    }

    // Read effective modes, including header modes. Capture only modes consumed
    // before this section writes them; those may need restoration on a repeat.
    private static TracePass Trace(List<Line> lines, int from, int to, State state, bool skip, string name, WorkOffsetRules rules)
    {
        TracePass trace = new TracePass();
        state.Written.Clear(); state.Required.Clear();
        bool length = false, h = false, x = false, y = false, z = false, home = false;
        for (int i = from; i < to; i++)
        {
            Line line = lines[i]; if (line.Optional && skip) continue;
            decimal previousMotion = state.Get("motion");
            if (line.Has('G', 43) && !line.Optional) length = true;
            if (line.Has('H') && !line.Optional) h = true;
            Update(state, line);
            if (line.Has('G', 4))
            {
                if (line.Axes || line.Has('G', 28) || line.Has('G', 53)) throw Error(name, line.Number, "\u043E\u0436\u0438\u0434\u0430\u0435\u0442\u0441\u044F \u0432\u044B\u0434\u0435\u0440\u0436\u043A\u0430 G04 P \u0431\u0435\u0437 \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u044F \u043E\u0441\u0435\u0439.");
                continue;
            }
            if (Return(line, state, rules, name, ref home))
            {
                trace.Add(line, (line.Has('G', 28) ? "G28;" : "G53;") + state.Signature("units", "cutter", "length", "H"));
                continue;
            }
            decimal motion = state.Get("motion"); bool cycle = Cycle(motion);
            bool explicitCycle = false;
            foreach (Word w in line.Words) if (w.Letter == 'G' && Cycle(w.Value)) explicitCycle = true;
            bool arc = (motion == 2 || motion == 3) && (line.Has('I') || line.Has('J') || line.Has('K'));
            if (!line.Axes && !explicitCycle && !arc) continue;
            if (motion != 0 && motion != 1 && motion != 2 && motion != 3 && !cycle)
                throw Error(name, line.Number, "\u0434\u043B\u044F \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u044F \u043D\u0435 \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0451\u043D G00/G01/G02/G03 \u0438\u043B\u0438 \u0446\u0438\u043A\u043B.");
            if (!z)
            {
                if (line.Optional) throw Error(name, line.Number, "\u043D\u0430\u0447\u0430\u043B\u044C\u043D\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434 \u043F\u043E\u043C\u0435\u0447\u0435\u043D /. \u041E\u043D \u0434\u043E\u043B\u0436\u0435\u043D \u0432\u044B\u043F\u043E\u043B\u043D\u044F\u0442\u044C\u0441\u044F \u0438 \u043F\u0440\u0438 \u0432\u043A\u043B\u044E\u0447\u0451\u043D\u043D\u043E\u043C \u043F\u0440\u043E\u043F\u0443\u0441\u043A\u0435 \u043A\u0430\u0434\u0440\u043E\u0432.");
                if (state.Get("distance") != 90) throw Error(name, line.Number, "\u043D\u0430\u0447\u0430\u043B\u044C\u043D\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434: \u043D\u0435 \u0437\u0430\u0434\u0430\u043D \u0430\u0431\u0441\u043E\u043B\u044E\u0442\u043D\u044B\u0439 \u0440\u0435\u0436\u0438\u043C G90 \u0432 \u0448\u0430\u043F\u043A\u0435 \u0438\u043B\u0438 \u0443\u0447\u0430\u0441\u0442\u043A\u0435 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430.");
                if (motion != 0) throw Error(name, line.Number, "\u043D\u0430\u0447\u0430\u043B\u044C\u043D\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434: \u043D\u0443\u0436\u0435\u043D \u0434\u0435\u0439\u0441\u0442\u0432\u0443\u044E\u0449\u0438\u0439 G00 \u0434\u043E \u043E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u0438.");
                if (state.Get("cutter") != 40) throw Error(name, line.Number, "\u043D\u0430\u0447\u0430\u043B\u044C\u043D\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434: \u043D\u0435 \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0435\u043D\u0430 \u043E\u0442\u043C\u0435\u043D\u0430 \u043A\u043E\u0440\u0440\u0435\u043A\u0446\u0438\u0438 G40 \u0432 \u0448\u0430\u043F\u043A\u0435 \u0438\u043B\u0438 \u0443\u0447\u0430\u0441\u0442\u043A\u0435 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430.");
                if (state.Read("offset") < 54 || state.Get("offset") > 59) throw Error(name, line.Number, "\u0434\u043E \u043F\u043E\u0434\u0445\u043E\u0434\u0430 \u043D\u0435 \u0432\u044B\u0431\u0440\u0430\u043D\u0430 \u043F\u0440\u0438\u0432\u044F\u0437\u043A\u0430 G54\u2013G59.");
                if (line.Has('Z'))
                {
                    if (!x || !y) throw Error(name, line.Number, "\u0434\u043E \u043F\u0435\u0440\u0432\u043E\u0433\u043E \u043F\u043E\u0434\u0445\u043E\u0434\u0430 Z \u0434\u043E\u043B\u0436\u043D\u044B \u0431\u044B\u0442\u044C \u044F\u0432\u043D\u043E \u0437\u0430\u0434\u0430\u043D\u044B \u043E\u0431\u0435 \u043A\u043E\u043E\u0440\u0434\u0438\u043D\u0430\u0442\u044B X \u0438 Y; \u0434\u043E\u043F\u0443\u0441\u043A\u0430\u044E\u0442\u0441\u044F \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u0435 \u043A\u0430\u0434\u0440\u044B X \u0438 Y.");
                    if (line.Has('X') || line.Has('Y')) throw Error(name, line.Number, "\u043F\u0435\u0440\u0432\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434 Z \u0441\u043E\u0432\u043C\u0435\u0449\u0451\u043D \u0441 X/Y. \u0414\u043B\u044F \u043F\u0435\u0440\u0435\u043D\u043E\u0441\u0430 \u043C\u0435\u0436\u0434\u0443 \u043F\u0440\u0438\u0432\u044F\u0437\u043A\u0430\u043C\u0438 \u043D\u0443\u0436\u0435\u043D \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434 Z.");
                    if (!length || !h || state.Get("length") != 43 || state.Get("H") <= 0)
                        throw Error(name, line.Number, "\u043F\u0435\u0440\u0432\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434 Z: \u0443\u0447\u0430\u0441\u0442\u043E\u043A \u0434\u043E\u043B\u0436\u0435\u043D \u044F\u0432\u043D\u043E \u0432\u043A\u043B\u044E\u0447\u0430\u0442\u044C G43 \u0438 \u043F\u043E\u043B\u043E\u0436\u0438\u0442\u0435\u043B\u044C\u043D\u044B\u0439 H, \u0432\u043C\u0435\u0441\u0442\u0435 \u0438\u043B\u0438 \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u043C\u0438 \u043A\u0430\u0434\u0440\u0430\u043C\u0438.");
                    z = true;
                }
                else { if (line.Has('X')) x = true; if (line.Has('Y')) y = true; }
            }
            if (cycle && previousMotion != motion && (!line.Has('Z') || !line.Has('R') || !line.Has('F')))
                throw Error(name, line.Number, "\u043F\u0435\u0440\u0432\u044B\u0439 \u043A\u0430\u0434\u0440 \u0446\u0438\u043A\u043B\u0430 \u0434\u043E\u043B\u0436\u0435\u043D \u044F\u0432\u043D\u043E \u0437\u0430\u0434\u0430\u0432\u0430\u0442\u044C Z, R \u0438 F.");
            if (motion != 0 && (!z || state.Get("F") <= 0 || state.Get("S") <= 0 || (state.Get("spindle") != 3 && state.Get("spindle") != 4)))
                throw Error(name, line.Number, "\u043F\u0435\u0440\u0435\u0434 \u043E\u0431\u0440\u0430\u0431\u043E\u0442\u043A\u043E\u0439 \u043D\u0443\u0436\u043D\u044B \u043F\u043E\u0434\u0445\u043E\u0434 Z, \u043F\u043E\u043B\u043E\u0436\u0438\u0442\u0435\u043B\u044C\u043D\u044B\u0435 F \u0438 S, \u0440\u0430\u0431\u043E\u0442\u0430\u044E\u0449\u0438\u0439 \u0448\u043F\u0438\u043D\u0434\u0435\u043B\u044C M03/M04.");
            string signature = state.Signature("motion", "distance", "plane", "units", "cutter", "path");
            if (line.Has('Z') || motion != 0) signature += state.Signature("length", "H");
            if (motion != 0) signature += state.Signature("feedmode", "F", "spindle", "S", "mist", "flood");
            if (state.Get("cutter") == 41 || state.Get("cutter") == 42) signature += state.Signature("D");
            if (cycle) signature += state.Signature("return", "R", "P", "Q");
            trace.Add(line, signature);
            if (line.Has('Z') || cycle) home = false;
        }
        int last = to > from ? lines[to - 1].Number : lines[from - 1].Number;
        if (!x || !y || !z) throw Error(name, last, "\u0432 \u0443\u0447\u0430\u0441\u0442\u043A\u0435 \u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D \u043F\u043E\u043B\u043D\u044B\u0439 \u043F\u043E\u0434\u0445\u043E\u0434 X, Y, \u0437\u0430\u0442\u0435\u043C Z.");
        if (!home) throw Error(name, last, "\u0432 \u043A\u043E\u043D\u0446\u0435 \u0443\u0447\u0430\u0441\u0442\u043A\u0430 \u043D\u0435 \u043F\u043E\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0451\u043D \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u0439 \u0431\u0435\u0437\u0443\u0441\u043B\u043E\u0432\u043D\u044B\u0439 \u043E\u0442\u0432\u043E\u0434 Z: G91 G28 Z0 \u043B\u0438\u0431\u043E \u043D\u0430\u0441\u0442\u0440\u043E\u0435\u043D\u043D\u044B\u0439 G53. \u0420\u0430\u0431\u043E\u0447\u0430\u044F \u0432\u044B\u0441\u043E\u0442\u0430 Z \u0438 \u043E\u0442\u0432\u043E\u0434 \u0441 / \u043D\u0435 \u043F\u043E\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0430\u044E\u0442 \u043F\u0435\u0440\u0435\u0445\u043E\u0434 \u043C\u0435\u0436\u0434\u0443 \u043F\u0440\u0438\u0432\u044F\u0437\u043A\u0430\u043C\u0438.");
        if (state.Get("cutter") != 40) throw Error(name, last, "\u0432 \u043A\u043E\u043D\u0446\u0435 \u0443\u0447\u0430\u0441\u0442\u043A\u0430 \u043D\u0435 \u043E\u0442\u043C\u0435\u043D\u0435\u043D\u0430 \u043A\u043E\u0440\u0440\u0435\u043A\u0446\u0438\u044F \u0440\u0430\u0434\u0438\u0443\u0441\u0430: \u043D\u0443\u0436\u0435\u043D G40.");
        if (Cycle(state.Get("motion"))) throw Error(name, last, "\u0432 \u043A\u043E\u043D\u0446\u0435 \u0443\u0447\u0430\u0441\u0442\u043A\u0430 \u043E\u0441\u0442\u0430\u043B\u0441\u044F \u0430\u043A\u0442\u0438\u0432\u043D\u044B\u0439 \u0446\u0438\u043A\u043B: \u043D\u0443\u0436\u043D\u0430 \u043E\u0442\u043C\u0435\u043D\u0430 G80.");
        trace.Required = new Dictionary<string, decimal>(state.Required);
        return trace;
    }

    private static void NeedRestore(Dictionary<string, decimal> restore, TracePass original, State end, string name, int line)
    {
        foreach (KeyValuePair<string, decimal> pair in original.Required)
        {
            if (pair.Key == "offset" || pair.Value == end.Get(pair.Key)) continue;
            decimal previous;
            if (restore.TryGetValue(pair.Key, out previous) && previous != pair.Value)
                throw Error(name, line, "\u0440\u0435\u0436\u0438\u043C " + pair.Key + " \u0437\u0430\u0432\u0438\u0441\u0438\u0442 \u043E\u0442 \u043F\u0440\u043E\u043F\u0443\u0441\u043A\u0430 \u043A\u0430\u0434\u0440\u043E\u0432 /. \u0415\u0434\u0438\u043D\u044B\u0439 \u043F\u043E\u0432\u0442\u043E\u0440 \u0431\u0435\u0437 \u0438\u0437\u043C\u0435\u043D\u0435\u043D\u0438\u044F \u043B\u043E\u0433\u0438\u043A\u0438 \u043D\u0435 \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0451\u043D.");
            // Never synthesize a tool/corrector selection, spindle/coolant action,
            // cycle, coordinate or controller-specific M-code.
            bool mode = pair.Key == "distance" || pair.Key == "plane" || pair.Key == "units" ||
                pair.Key == "path" || pair.Key == "feedmode" || pair.Key == "return" ||
                (pair.Key == "cutter" && pair.Value == 40) ||
                (pair.Key == "motion" && (pair.Value == 0 || pair.Value == 80));
            if (!mode || pair.Value < 0)
                throw Error(name, line, "\u043F\u043E\u0432\u0442\u043E\u0440 \u043C\u0435\u043D\u044F\u0435\u0442 \u0443\u043D\u0430\u0441\u043B\u0435\u0434\u043E\u0432\u0430\u043D\u043D\u044B\u0439 \u0440\u0435\u0436\u0438\u043C " + pair.Key + ". \u0417\u0430\u0434\u0430\u0439\u0442\u0435 \u0435\u0433\u043E \u044F\u0432\u043D\u043E \u0432 \u043D\u0430\u0447\u0430\u043B\u0435 \u0443\u0447\u0430\u0441\u0442\u043A\u0430; \u043D\u0435\u0438\u0437\u0432\u0435\u0441\u0442\u043D\u044B\u0435 \u0437\u043D\u0430\u0447\u0435\u043D\u0438\u044F \u0438 \u043A\u043E\u043C\u0430\u043D\u0434\u044B \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430/\u0448\u043F\u0438\u043D\u0434\u0435\u043B\u044F \u0441\u043A\u0440\u0438\u043F\u0442 \u043D\u0435 \u043F\u0440\u0438\u0434\u0443\u043C\u044B\u0432\u0430\u0435\u0442.");
            restore[pair.Key] = pair.Value;
        }
    }
    private static string Prefix(Dictionary<string, decimal> restore, bool offsetNeeded, int offset, string newline)
    {
        StringBuilder result = new StringBuilder();
        foreach (string key in new string[] { "units", "plane", "distance", "cutter", "path", "feedmode", "return", "motion" })
        {
            decimal value;
            if (restore != null && restore.TryGetValue(key, out value)) result.Append('G').Append(value.ToString(CultureInfo.InvariantCulture)).Append(newline);
        }
        if (offsetNeeded) result.Append('G').Append(53 + offset).Append(newline);
        return result.ToString();
    }
    private static void Compare(TracePass original, TracePass repeated, string name, int line)
    {
        if (original.Movements.Count != repeated.Movements.Count) throw Error(name, line, "\u0438\u0437\u043C\u0435\u043D\u0438\u043B\u043E\u0441\u044C \u0447\u0438\u0441\u043B\u043E \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u0439 \u043F\u0440\u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u0435 \u0443\u0447\u0430\u0441\u0442\u043A\u0430.");
        for (int i = 0; i < original.Movements.Count; i++)
            if (original.Movements[i] != repeated.Movements[i])
                throw Error(name, original.Lines[i], "\u043F\u0440\u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u0435 \u043C\u0435\u043D\u044F\u044E\u0442\u0441\u044F \u0434\u0435\u0439\u0441\u0442\u0432\u0443\u044E\u0449\u0438\u0435 \u0440\u0435\u0436\u0438\u043C\u044B \u0434\u0432\u0438\u0436\u0435\u043D\u0438\u044F, \u043A\u043E\u0440\u0440\u0435\u043A\u0446\u0438\u0438, \u0448\u043F\u0438\u043D\u0434\u0435\u043B\u044F \u0438\u043B\u0438 \u043F\u043E\u0434\u0430\u0447\u0438.\r\n\u041F\u0435\u0440\u0432\u044B\u0439 \u043F\u0440\u043E\u0445\u043E\u0434: " + original.Movements[i] + "\r\n\u041F\u043E\u0432\u0442\u043E\u0440: " + repeated.Movements[i]);
    }
    private static string Newline(string text, Line line)
    {
        int end = line.End;
        return end > 0 && text[end - 1] == '\n' ? (end > 1 && text[end - 2] == '\r' ? "\r\n" : "\n") : "\r";
    }

    internal static byte[] Rewrite(byte[] raw, string name, int[] offsets)
    { return Rewrite(raw, name, offsets, new WorkOffsetRules()); }

    internal static byte[] Rewrite(byte[] raw, string name, int[] offsets, WorkOffsetRules rules)
    {
        if (offsets == null) return raw;
        try { return RewriteCore(raw, name, offsets, rules); }
        catch (WorkOffsetException ex) { ex.AddContext(raw, offsets, rules); throw; }
    }

    private static byte[] RewriteCore(byte[] raw, string name, int[] offsets, WorkOffsetRules rules)
    {
        Validate(offsets);
        if (raw == null || raw.Length == 0) throw Error(name, 0, "\u043F\u0443\u0441\u0442\u0430\u044F \u0423\u041F.");
        // Latin-1 maps bytes one-to-one, including original UTF-8/ANSI comments.
        string text = Encoding.GetEncoding(28591).GetString(raw);
        List<Line> lines = Parse(text, name);
        bool machineCoordinates = lines.Exists(delegate(Line line) { return line.Has('G', 53); });
        int machineUnits = -1;
        List<int> changes = new List<int>();
        int header = -1, ending = -1, baseOffset = -1; bool closed = false, opening = false;
        for (int i = 0; i < lines.Count; i++)
        {
            Line line = lines[i];
            if (line.Percent)
            {
                if (closed || (header < 0 && opening)) throw Error(name, line.Number, "\u043B\u0438\u0448\u043D\u0438\u0439 \u0440\u0430\u0437\u0434\u0435\u043B\u0438\u0442\u0435\u043B\u044C %.");
                if (header < 0) opening = true; else { if (ending < 0) throw Error(name, line.Number, "% \u0434\u043E \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u044F \u0423\u041F."); closed = true; }
                continue;
            }
            if (line.Empty) continue;
            if (closed || ending >= 0) throw Error(name, line.Number, "\u043A\u043E\u043C\u0430\u043D\u0434\u044B \u043F\u043E\u0441\u043B\u0435 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u044F \u0423\u041F \u0438\u043B\u0438 \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C \u0432 \u0444\u0430\u0439\u043B\u0435.");
            if (header < 0)
            {
                if (line.Optional || line.Words.Count != (line.Has('N') ? 2 : 1) || !line.Has('O') || line.Value('O') < 1)
                    throw Error(name, line.Number, "\u043E\u0436\u0438\u0434\u0430\u0435\u0442\u0441\u044F \u043E\u0434\u0438\u043D \u0447\u0438\u0441\u043B\u043E\u0432\u043E\u0439 O-\u0437\u0430\u0433\u043E\u043B\u043E\u0432\u043E\u043A.");
                header = i; continue;
            }
            if (line.Has('O')) throw Error(name, line.Number, "\u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E O-\u0437\u0430\u0433\u043E\u043B\u043E\u0432\u043A\u043E\u0432.");
            foreach (Word w in line.Words)
                if (machineCoordinates && w.Letter == 'G' && (w.Value == 20 || w.Value == 21))
                {
                    if (machineUnits >= 0 && machineUnits != (int)w.Value)
                        throw Error(name, line.Number, "\u0441\u043C\u0435\u043D\u0430 G20/G21 \u0432\u043D\u0443\u0442\u0440\u0438 \u0423\u041F \u0441 G53 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F: WorkOffsetG53Z \u0437\u0430\u0434\u0430\u043D \u0432 \u043E\u0434\u043D\u043E\u0439 \u0441\u0438\u0441\u0442\u0435\u043C\u0435 \u0435\u0434\u0438\u043D\u0438\u0446.");
                    machineUnits = (int)w.Value;
                }
            foreach (Word w in line.Words)
                if (w.Letter == 'G' && w.Value >= 54 && w.Value <= 59)
                {
                    int current = Decimal.ToInt32(w.Value);
                    if (baseOffset >= 0 && baseOffset != current) throw Error(name, line.Number, "\u0438\u0441\u0445\u043E\u0434\u043D\u0430\u044F \u0423\u041F \u0443\u0436\u0435 \u0438\u0441\u043F\u043E\u043B\u044C\u0437\u0443\u0435\u0442 \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u043F\u0440\u0438\u0432\u044F\u0437\u043E\u043A.");
                    baseOffset = current;
                }
            if (line.Has('M', 6))
            {
                if (line.Optional) throw Error(name, line.Number, "\u0443\u0441\u043B\u043E\u0432\u043D\u0430\u044F \u0441\u043C\u0435\u043D\u0430 \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F.");
                int count = 0;
                foreach (Word w in line.Words)
                {
                    if (w.Letter == 'M') count++;
                    if (w.Letter != 'N' && w.Letter != 'T' && !(w.Letter == 'M' && w.Value == 6))
                        throw Error(name, line.Number, "M06 \u0434\u043E\u043B\u0436\u0435\u043D \u0431\u044B\u0442\u044C \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u043C \u043A\u0430\u0434\u0440\u043E\u043C, \u0434\u043E\u043F\u0443\u0441\u043A\u0430\u044E\u0442\u0441\u044F N \u0438 T.");
                }
                if (count != 1) throw Error(name, line.Number, "\u043F\u043E\u0432\u0442\u043E\u0440\u044F\u044E\u0449\u0430\u044F\u0441\u044F \u043A\u043E\u043C\u0430\u043D\u0434\u0430 M06.");
                changes.Add(i);
            }
            if (line.Has('M', 30) || line.Has('M', 2))
            {
                if (line.Optional) throw Error(name, line.Number, "\u0443\u0441\u043B\u043E\u0432\u043D\u043E\u0435 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u0435 \u0423\u041F.");
                int count = 0;
                foreach (Word w in line.Words)
                {
                    if (w.Letter != 'N' && !(w.Letter == 'M' && (w.Value == 30 || w.Value == 2)))
                        throw Error(name, line.Number, "\u043E\u0436\u0438\u0434\u0430\u0435\u0442\u0441\u044F \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u044B\u0439 \u043F\u043E\u0441\u043B\u0435\u0434\u043D\u0438\u0439 \u043A\u0430\u0434\u0440 M30/M02.");
                    if (w.Letter == 'M') count++;
                }
                if (count != 1) throw Error(name, line.Number, "\u043F\u043E\u0432\u0442\u043E\u0440\u044F\u044E\u0449\u0435\u0435\u0441\u044F \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u0435 \u0423\u041F.");
                ending = i;
            }
        }
        if (header < 0 || ending < 0 || changes.Count == 0 || baseOffset < 0)
            throw Error(name, 0, "\u043D\u0443\u0436\u043D\u044B O-\u0437\u0430\u0433\u043E\u043B\u043E\u0432\u043E\u043A, \u0441\u043C\u0435\u043D\u044B \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430 M06, G54\u2013G59 \u0438 \u0437\u0430\u0432\u0435\u0440\u0448\u0435\u043D\u0438\u0435 M30/M02.");
        bool initializeFeed = NeedsInitialFeedPerMinute(lines);
        string initialFeed = "";
        if (initializeFeed)
        {
            // Match the line ending of the first M06; add no files or side data.
            int end = lines[changes[0]].End;
            string newline = text[end - 1] == '\n' ? (end > 1 && text[end - 2] == '\r' ? "\r\n" : "\n") : "\r";
            initialFeed = "G94" + newline;
        }
        List<Dictionary<string, decimal>> restorations = new List<Dictionary<string, decimal>>();
        bool[] insertOffset = new bool[changes.Count];
        for (int i = 0; i < changes.Count; i++) restorations.Add(new Dictionary<string, decimal>());
        // First collect requirements for both states of the block-delete switch.
        // Then validate exactly the common prefixes that will be emitted.
        for (int validation = 0; validation < 2; validation++)
            foreach (bool skip in new bool[] { false, true })
            {
                State state = new State(); int at = header + 1; bool headerHome = false;
                for (int section = 0; section < changes.Count; section++)
                {
                    int change = changes[section], to = section + 1 < changes.Count ? changes[section + 1] : ending;
                    for (; at <= change; at++)
                    {
                        Line line = lines[at]; if (skip && line.Optional) continue;
                        Update(state, line);
                        if (section == 0 && line.Axes && !Return(line, state, rules, name, ref headerHome))
                            throw Error(name, line.Number, "\u0434\u0432\u0438\u0436\u0435\u043D\u0438\u0435 \u0434\u043E \u043F\u0435\u0440\u0432\u043E\u0439 \u0441\u043C\u0435\u043D\u044B \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u0430 \u043D\u0435 \u043C\u043E\u0436\u0435\u0442 \u0431\u044B\u0442\u044C \u043F\u043E\u0432\u0442\u043E\u0440\u0435\u043D\u043E.");
                    }
                    if (state.Get("T") < 1) throw Error(name, lines[change].Number, "\u043D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0438\u0442\u044C T \u0434\u043B\u044F M06.");
                    if (section == 0 && initializeFeed) state.Set("feedmode", 94);
                    TracePass original = Trace(lines, change + 1, to, state, skip, name, rules);
                    if (validation == 0)
                    {
                        if (offsets.Length > 1) NeedRestore(restorations[section], original, state, name, lines[change].Number);
                        if (original.Required.ContainsKey("offset")) insertOffset[section] = true;
                    }
                    else if (offsets.Length > 1)
                    {
                        State repeated = state.Copy();
                        foreach (KeyValuePair<string, decimal> pair in restorations[section]) repeated.Set(pair.Key, pair.Value);
                        if (insertOffset[section]) repeated.Set("offset", baseOffset);
                        TracePass again = Trace(lines, change + 1, to, repeated, skip, name, rules);
                        Compare(original, again, name, lines[change].Number);
                        // The last repeated pass must leave exactly the original modes
                        // for the next tool. Preselection T is deliberately not restored.
                        foreach (KeyValuePair<string, decimal> pair in state.Values)
                            if (pair.Key != "offset" && repeated.Get(pair.Key) != pair.Value)
                                throw Error(name, lines[change].Number, "\u043F\u043E\u0432\u0442\u043E\u0440 \u043C\u0435\u043D\u044F\u0435\u0442 \u043A\u043E\u043D\u0435\u0447\u043D\u044B\u0439 \u0440\u0435\u0436\u0438\u043C " + pair.Key + " \u043F\u0435\u0440\u0435\u0434 \u0441\u043B\u0435\u0434\u0443\u044E\u0449\u0438\u043C \u0438\u043D\u0441\u0442\u0440\u0443\u043C\u0435\u043D\u0442\u043E\u043C.");
                    }
                    at = to;
                }
            }
        long length = (long)raw.Length + initialFeed.Length;
        for (int i = 0; i < changes.Count; i++)
        {
            int from = lines[changes[i]].End, to = lines[i + 1 < changes.Count ? changes[i + 1] : ending].Start;
            length += (long)(to - from) * (offsets.Length - 1);
            string newline = Newline(text, lines[changes[i]]);
            length += (long)Prefix(restorations[i], false, 1, newline).Length * (offsets.Length - 1);
            if (insertOffset[i]) length += (long)(3 + newline.Length) * offsets.Length;
        }
        if (length > 512L * 1024 * 1024) throw Error(name, 0, "\u0440\u0435\u0437\u0443\u043B\u044C\u0442\u0430\u0442 \u043F\u043E\u0432\u0442\u043E\u0440\u0435\u043D\u0438\u044F \u043F\u0440\u0435\u0432\u044B\u0448\u0430\u0435\u0442 512 \u041C\u0411.");
        StringBuilder result = new StringBuilder((int)length);
        int position = 0;
        for (int i = 0; i < changes.Count; i++)
        {
            int from = lines[changes[i]].End, to = lines[i + 1 < changes.Count ? changes[i + 1] : ending].Start;
            Append(result, text, lines, position, from, offsets[0]);
            if (i == 0) result.Append(initialFeed);
            string newline = Newline(text, lines[changes[i]]);
            for (int pass = 0; pass < offsets.Length; pass++)
            {
                result.Append(Prefix(pass == 0 ? null : restorations[i], insertOffset[i], offsets[pass], newline));
                Append(result, text, lines, from, to, offsets[pass]);
            }
            position = to;
        }
        result.Append(text, position, text.Length - position);
        return Encoding.GetEncoding(28591).GetBytes(result.ToString());
    }
    private static void Append(StringBuilder result, string text, List<Line> lines, int from, int to, int offset)
    {
        int position = from;
        foreach (Line line in lines)
        {
            if (line.End <= from) continue;
            if (line.Start >= to) break;
            foreach (Word w in line.Words)
                if (w.Start >= from && w.Start < to && w.Letter == 'G' && w.Value >= 54 && w.Value <= 59)
                {
                    result.Append(text, position, w.Start - position).Append((53 + offset).ToString(CultureInfo.InvariantCulture));
                    position = w.Start + w.Length;
                }
        }
        result.Append(text, position, to - position);
    }
}


// Reuse the registered Windows Forms owner first; otherwise use the default context.
// Separate journal contexts can otherwise register the same Win32 window classes.
// Reflection keeps the same journal compatible with older .NET Framework NX hosts.
// Read-only ownership check: do not unregister, replace or patch host window classes.
internal static class NativeFormsOwner
{
    private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    internal static Assembly Find()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
        return Find(AppDomain.CurrentDomain.GetAssemblies(), RegisteredProcedure);
    }

    internal static Assembly Find(Assembly[] assemblies, Func<string, IntPtr> registeredProcedure)
    {
        Assembly owner = null;
        foreach (Assembly assembly in assemblies)
        {
            if (!String.Equals(assembly.GetName().Name, "System.Windows.Forms", StringComparison.Ordinal)) continue;
            if (!OwnsRegisteredClasses(assembly, registeredProcedure)) continue;
            if (owner != null && !Object.ReferenceEquals(owner, assembly))
                throw new InvalidOperationException("\u0412 \u044D\u0442\u043E\u043C \u0441\u0435\u0430\u043D\u0441\u0435 NX \u043E\u043A\u043E\u043D\u043D\u044B\u0435 \u043A\u043B\u0430\u0441\u0441\u044B \u043F\u0440\u0438\u043D\u0430\u0434\u043B\u0435\u0436\u0430\u0442 \u0440\u0430\u0437\u043D\u044B\u043C \u043A\u043E\u043F\u0438\u044F\u043C Windows Forms. \u041F\u043E\u043B\u043D\u043E\u0441\u0442\u044C\u044E \u0437\u0430\u043A\u0440\u043E\u0439\u0442\u0435 NX, \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u0435 \u0435\u0433\u043E \u0437\u0430\u043D\u043E\u0432\u043E \u0438 \u0441\u043D\u0430\u0447\u0430\u043B\u0430 \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u0435 \u044D\u0442\u043E\u0442 \u0441\u043A\u0440\u0438\u043F\u0442.");
            owner = assembly;
        }
        return owner;
    }

    private static FieldInfo Field(Type type, params string[] names)
    {
        foreach (string name in names)
        {
            FieldInfo field = type.GetField(name, Fields);
            if (field != null) return field;
        }
        return null;
    }

    private static bool OwnsRegisteredClasses(Assembly assembly, Func<string, IntPtr> registeredProcedure)
    {
        Type native = assembly.GetType("System.Windows.Forms.NativeWindow", false);
        Type wc = native == null ? null : native.GetNestedType("WindowClass", BindingFlags.NonPublic);
        if (wc == null) return false;
        // .NET 6/8+ and the older .NET Framework use different field spellings.
        FieldInfo cache = Field(wc, "s_cache", "cache");
        FieldInfo next = Field(wc, "_next", "next");
        FieldInfo name = Field(wc, "_windowClassName", "windowClassName");
        FieldInfo procedure = Field(wc, "_windProc", "windProc", "windowProc");
        if (cache == null || next == null || name == null || procedure == null) return false;
        object entry = cache.GetValue(null);
        HashSet<object> seen = new HashSet<object>();
        while (entry != null && seen.Add(entry))
        {
            string className = name.GetValue(entry) as string;
            Delegate callback = procedure.GetValue(entry) as Delegate;
            if (!String.IsNullOrEmpty(className) && callback != null)
            {
                IntPtr actual = registeredProcedure(className);
                // A cache entry alone is not evidence: the native registration
                // must still point to this exact assembly's managed callback.
                if (actual != IntPtr.Zero && actual == Marshal.GetFunctionPointerForDelegate(callback)) return true;
            }
            entry = next.GetValue(entry);
        }
        return false;
    }

    private static IntPtr RegisteredProcedure(string className)
    {
        WindowClassInfo info;
        return GetClassInfoW(GetModuleHandleW(null), className, out info) ? info.Procedure : IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClassInfo
    {
        internal uint Style;
        internal IntPtr Procedure;
        internal int ClassExtra, WindowExtra;
        internal IntPtr Instance, Icon, Cursor, Background, MenuName, ClassName;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClassInfoW(IntPtr instance, string className, out WindowClassInfo info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string moduleName);
}


internal static class SharedFormsAssembly
{
    internal static Assembly Load()
    {
        Assembly registeredOwner = NativeFormsOwner.Find();
        if (registeredOwner != null)
        {
            // Keep the callback-owning assembly alive for the NX process. A
            // journal may unload, but its native class callbacks must not vanish.
            // Only an Assembly reference is stored; no journal UI or files.
            AppDomain.CurrentDomain.SetData("NX_Postprocess_To_Machine.FormsOwner", registeredOwner);
            return registeredOwner;
        }
        AssemblyName name = new AssemblyName("System.Windows.Forms");
        Type contextType = typeof(object).Assembly.GetType("System.Runtime.Loader.AssemblyLoadContext", false);
        if (contextType == null)
        {
            // .NET Framework: one Forms instance per current AppDomain, as before.
            foreach (Assembly existing in AppDomain.CurrentDomain.GetAssemblies())
                if (String.Equals(existing.GetName().Name, name.Name, StringComparison.Ordinal)) return existing;
            return Assembly.Load(name);
        }

        object sharedContext = contextType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static).GetValue(null, null);
        MethodInfo getContext = contextType.GetMethod("GetLoadContext", BindingFlags.Public | BindingFlags.Static,
            null, new Type[] { typeof(Assembly) }, null);
        foreach (Assembly existing in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!String.Equals(existing.GetName().Name, name.Name, StringComparison.Ordinal)) continue;
            if (Object.ReferenceEquals(getContext.Invoke(null, new object[] { existing }), sharedContext)) return existing;
        }

        // Never use Assembly.Load here: from an NX journal it may bind in that
        // journal's private context. Never fall back to an arbitrary loaded copy.
        MethodInfo load = contextType.GetMethod("LoadFromAssemblyName", BindingFlags.Public | BindingFlags.Instance,
            null, new Type[] { typeof(AssemblyName) }, null);
        Assembly result;
        try { result = (Assembly)load.Invoke(sharedContext, new object[] { name }); }
        catch (TargetInvocationException ex)
        {
            throw new InvalidOperationException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0437\u0430\u0433\u0440\u0443\u0437\u0438\u0442\u044C \u043E\u0431\u0449\u0443\u044E \u043E\u043A\u043E\u043D\u043D\u0443\u044E \u0431\u0438\u0431\u043B\u0438\u043E\u0442\u0435\u043A\u0443 NX. \u041F\u043E\u043B\u043D\u043E\u0441\u0442\u044C\u044E \u0437\u0430\u043A\u0440\u043E\u0439\u0442\u0435 NX \u0438 \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u0435 \u0435\u0433\u043E \u0437\u0430\u043D\u043E\u0432\u043E.", ex.InnerException ?? ex);
        }
        if (!Object.ReferenceEquals(getContext.Invoke(null, new object[] { result }), sharedContext))
            throw new InvalidOperationException("NX \u0432\u0435\u0440\u043D\u0443\u043B \u043E\u0442\u0434\u0435\u043B\u044C\u043D\u0443\u044E \u043A\u043E\u043F\u0438\u044E \u043E\u043A\u043E\u043D\u043D\u043E\u0439 \u0431\u0438\u0431\u043B\u0438\u043E\u0442\u0435\u043A\u0438 \u0432\u043C\u0435\u0441\u0442\u043E \u043E\u0431\u0449\u0435\u0439. \u041F\u043E\u043B\u043D\u043E\u0441\u0442\u044C\u044E \u0437\u0430\u043A\u0440\u043E\u0439\u0442\u0435 NX \u0438 \u0437\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u0435 \u0435\u0433\u043E \u0437\u0430\u043D\u043E\u0432\u043E.");
        return result;
    }
}


internal static class ScriptInfo
{
    internal const string SCRIPT_VERSION = "V2.02";
    internal static string Author { get { return WindowStamp; } }
    internal const string SCRIPT_NAME = "\u041F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u0438\u0440\u043E\u0432\u0430\u043D\u0438\u0435";
    private static readonly string WindowStamp = DecodeWindowStamp();

    private static string DecodeWindowStamp()
    {
        byte[] data = new byte[] { 63, 17, 83, 62, 221, 251, 241, 211, 234, 134, 164, 174, 153, 148, 215, 42, 89, 95, 10 };
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(data[i] ^ ((0x5D + i * 11) & 0xFF));
        return Encoding.UTF8.GetString(data);
    }

    internal static string WindowTitle(string detail)
    {
        string title = SCRIPT_NAME + " \u2014 " + SCRIPT_VERSION + " \u2014 " + WindowStamp;
        return String.IsNullOrEmpty(detail) ? title : title + " \u2014 " + detail;
    }
}

// The following code has no NX/UI dependency and is tested separately.
internal static class ToolDiameterNames
{
    // D10, D10ST, D0.5/D0,5, D=10, and common diameter symbols.
    // The left boundary allows underscores but rejects D within words/3D.
    // Capture the entire numeric candidate so malformed fractions/decimals fail closed.
    private static readonly Regex Diameter = new Regex(
        "(?<![\\p{L}\\p{Nd}])(?:D|\u00D8|\u2300|\u0424)\\s*(?:[=:]\\s*)?(?<value>[+-]?(?:[0-9]+|[.,][0-9]+)(?:[.,/][0-9]+)*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static bool TryRead(string name, out double diameter)
    {
        diameter = 0;
        MatchCollection matches = Diameter.Matches(name ?? "");
        if (matches.Count == 0) return false; // No diameter stated: nothing to compare.
        bool first = true;
        foreach (Match match in matches)
        {
            double value;
            if (!Double.TryParse(match.Groups["value"].Value.Replace(',', '.'),
                    NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) ||
                !IsPositiveFinite(value))
                throw new FormatException("\u041D\u0435\u043A\u043E\u0440\u0440\u0435\u043A\u0442\u043D\u044B\u0439 \u0434\u0438\u0430\u043C\u0435\u0442\u0440 \u0432 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0438: " + match.Value);
            if (!first && !Equal(diameter, value))
                throw new FormatException("\u0412 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0438 \u0443\u043A\u0430\u0437\u0430\u043D\u043E \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u0440\u0430\u0437\u043D\u044B\u0445 \u0434\u0438\u0430\u043C\u0435\u0442\u0440\u043E\u0432.");
            diameter = value; first = false;
        }
        return true;
    }
    internal static bool IsPositiveFinite(double value)
    { return value > 0 && !Double.IsNaN(value) && !Double.IsInfinity(value); }
    internal static bool Equal(double named, double actual)
    { return Math.Abs(named - actual) <= 0.000001; }
    internal static string Format(double value)
    { return value.ToString("G15", CultureInfo.InvariantCulture); }
}

internal static class ProgramPostAssignments
{
    internal static PostDefinition[] Repeat(PostDefinition post, int count)
    {
        if (post == null || count < 1) throw new ArgumentException("\u041D\u0435 \u0432\u044B\u0431\u0440\u0430\u043D \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440 \u0438\u043B\u0438 \u0441\u043F\u0438\u0441\u043E\u043A \u0423\u041F \u043F\u0443\u0441\u0442.");
        PostDefinition[] result = new PostDefinition[count];
        for (int i = 0; i < count; i++) result[i] = post;
        return result;
    }
    private static void CheckCount(PostDefinition[] posts, int count)
    {
        if (posts == null || count < 1 || posts.Length != count)
            throw new ArgumentException("\u041A\u0430\u0436\u0434\u043E\u0439 \u0423\u041F \u0434\u043E\u043B\u0436\u0435\u043D \u0431\u044B\u0442\u044C \u043D\u0430\u0437\u043D\u0430\u0447\u0435\u043D \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440.");
        for (int i = 0; i < posts.Length; i++)
            if (posts[i] == null) throw new ArgumentException("\u041D\u0435 \u043D\u0430\u0437\u043D\u0430\u0447\u0435\u043D \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440 \u0434\u043B\u044F \u0423\u041F \u2116" + (i + 1) + ".");
    }
    internal static void Validate(PostDefinition[] posts, int count)
    {
        CheckCount(posts, count);
        HashSet<string> validated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PostDefinition post in posts) if (validated.Add(post.Key)) post.Validate();
    }
    internal static string[] Extensions(PostDefinition[] posts, int count, string defaultExtension)
    {
        CheckCount(posts, count);
        string[] result = new string[count];
        for (int i = 0; i < count; i++) result[i] = PostFiles.Extension(posts[i].DefaultExtension ?? defaultExtension);
        return result;
    }
    internal static string Summary(PostDefinition[] posts)
    {
        List<string> names = new List<string>();
        foreach (PostDefinition post in posts) if (!names.Contains(post.Name)) names.Add(post.Name);
        return (names.Count == 1 ? "\u041F\u043E\u0441\u0442: " : "\u041F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440\u044B: ") + String.Join(", ", names.ToArray());
    }
    internal static string Describe(string[] names, PostDefinition[] posts, string[] extensions)
    {
        List<string> lines = new List<string>();
        for (int i = 0; i < names.Length; i++) lines.Add(names[i] + extensions[i] + " \u2192 " + posts[i].Name);
        return String.Join("\n", lines.ToArray());
    }
}

public sealed class PostDefinition
{
    public string Name;
    public string EventFile;
    public string DefinitionFile;
    public string DefaultExtension;
    public string WorkOffsetProfile = "Auto";
    public decimal? WorkOffsetG53Z;
    public PostDefinition(string name, string eventFile, string definitionFile)
    { Name = name; EventFile = eventFile; DefinitionFile = definitionFile; }
    public string Key { get { return (EventFile + "|" + DefinitionFile).ToUpperInvariant(); } }
    public void Validate()
    {
        if (!File.Exists(EventFile)) throw new FileNotFoundException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D TCL-\u0444\u0430\u0439\u043B \u043F\u043E\u0441\u0442\u0430 \u00AB" + Name + "\u00BB:\u000A" + EventFile);
        if (!File.Exists(DefinitionFile)) throw new FileNotFoundException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D DEF-\u0444\u0430\u0439\u043B \u043F\u043E\u0441\u0442\u0430 \u00AB" + Name + "\u00BB:\u000A" + DefinitionFile);
    }
}

public static class PostCatalog
{
    public static string FindRegistry(Func<string, string> environment)
    {
        string configured = environment("UGII_CAM_POST_CONFIG_FILE");
        if (!String.IsNullOrWhiteSpace(configured)) return Expand(configured, environment);
        string directory = environment("UGII_CAM_POST_DIR");
        if (!String.IsNullOrWhiteSpace(directory)) return IOPath.Combine(Expand(directory, environment), "template_post.dat");
        string baseDirectory = environment("UGII_BASE_DIR");
        if (!String.IsNullOrWhiteSpace(baseDirectory))
        {
            string standard = IOPath.Combine(Expand(baseDirectory, environment), @"MACH\resource\postprocessor\template_post.dat");
            if (File.Exists(standard)) return standard;
        }
        return "";
    }

    public static string Expand(string value, Func<string, string> environment)
    {
        string result = value.Trim().Trim('"');
        for (int attempt = 0; attempt < 12; attempt++)
        {
            string previous = result;
            result = Regex.Replace(result, @"\$\{([A-Za-z_][A-Za-z0-9_]*)\}|%([A-Za-z_][A-Za-z0-9_]*)%|\$([A-Za-z_][A-Za-z0-9_]*)",
                delegate(Match match)
                {
                    string key = match.Groups[1].Success ? match.Groups[1].Value :
                        (match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value);
                    string replacement = environment(key);
                    return String.IsNullOrEmpty(replacement) ? match.Value : replacement;
                });
            if (result == previous) break;
        }
        return result;
    }

    public static List<string> Csv(string line)
    {
        List<string> fields = new List<string>();
        StringBuilder field = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (c == ',' && !quoted) { fields.Add(field.ToString().Trim()); field.Length = 0; }
            else field.Append(c);
        }
        if (quoted) throw new FormatException("\u041D\u0435\u0437\u0430\u043A\u0440\u044B\u0442\u0430\u044F \u043A\u0430\u0432\u044B\u0447\u043A\u0430 \u0432 \u0441\u043F\u0438\u0441\u043A\u0435 \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440\u043E\u0432.");
        fields.Add(field.ToString().Trim());
        return fields;
    }

    public static List<PostDefinition> Read(string path, Func<string, string> environment)
    {
        string text;
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && ((bytes[0] == 255 && bytes[1] == 254) || (bytes[0] == 254 && bytes[1] == 255)))
        { using (StreamReader reader = new StreamReader(path, Encoding.UTF8, true)) text = reader.ReadToEnd(); }
        else
        {
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = Encoding.Default.GetString(bytes); }
        }
        List<PostDefinition> posts = new List<PostDefinition>();
        HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string directory = IOPath.GetDirectoryName(IOPath.GetFullPath(path));
        string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string input in lines)
        {
            string line = input.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
            List<string> fields = Csv(line);
            if (fields.Count < 3 || fields[0].Length == 0 || fields[1].Length == 0 || fields[2].Length == 0)
                throw new FormatException("\u041D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u0430\u044F \u0441\u0442\u0440\u043E\u043A\u0430 \u0441\u043F\u0438\u0441\u043A\u0430 \u043F\u043E\u0441\u0442\u043E\u0432:\u000A" + line);
            string tcl = Resolve(fields[1], directory, environment);
            string def = Resolve(fields[2], directory, environment);
            PostDefinition post = new PostDefinition(fields[0], tcl, def);
            if (keys.Add(post.Key)) posts.Add(post);
        }
        return posts;
    }

    private static string Resolve(string value, string directory, Func<string, string> environment)
    {
        string expanded = Expand(value, environment);
        if (Regex.IsMatch(expanded, @"\$\{|%[A-Za-z_][A-Za-z0-9_]*%|\$[A-Za-z_]")) return expanded;
        return IOPath.GetFullPath(IOPath.IsPathRooted(expanded) ? expanded : IOPath.Combine(directory, expanded));
    }
}

// INI is authoritative; the post-path editor preserves unrelated sections.
internal sealed class PostPathEntry
{
    internal string Name = "", Tcl = "", Def = "", Extension;
    internal IniSection Original;
}

// Edits only explicit post sections. Other sections and untouched lines are preserved.
internal sealed class MachineRootEntry
{
    internal string Name = "", DirectoryPath = "";
    internal IniEntry Original;
}

internal sealed class PostIniDocument
{
    internal readonly string Path;
    internal readonly List<PostPathEntry> Posts = new List<PostPathEntry>();
    internal readonly List<MachineRootEntry> MachineRoots = new List<MachineRootEntry>();
    internal RouterConfig UpdatedConfig;
    private readonly byte[] originalBytes;
    private readonly string originalText, newline;
    private readonly Encoding encoding;
    private readonly List<IniSection> sections;

    internal PostIniDocument(string path)
    {
        Path = IOPath.GetFullPath(path);
        if (File.Exists(Path))
        {
            originalBytes = File.ReadAllBytes(Path);
            int offset = 0;
            if (originalBytes.Length >= 2 && originalBytes[0] == 255 && originalBytes[1] == 254)
            { encoding = new UnicodeEncoding(false, true, true); offset = 2; }
            else if (originalBytes.Length >= 2 && originalBytes[0] == 254 && originalBytes[1] == 255)
            { encoding = new UnicodeEncoding(true, true, true); offset = 2; }
            else
            {
                bool bom = originalBytes.Length >= 3 && originalBytes[0] == 239 && originalBytes[1] == 187 && originalBytes[2] == 191;
                encoding = new UTF8Encoding(bom, true); if (bom) offset = 3;
            }
            try { originalText = encoding.GetString(originalBytes, offset, originalBytes.Length - offset); }
            catch (DecoderFallbackException) { throw new FormatException("\u0421\u043E\u0445\u0440\u0430\u043D\u0438\u0442\u0435 INI \u0432 UTF-8 \u0438\u043B\u0438 UTF-16 \u0441 BOM:\n" + Path); }
        }
        else { encoding = new UTF8Encoding(true, true); originalText = "[Settings]\r\nPostList=auto\r\n"; }
        Match ending = Regex.Match(originalText, "\\r\\n|\\r|\\n");
        newline = ending.Success ? ending.Value : "\r\n";
        sections = IniReader.Parse(originalText, Path);
        foreach (IniSection section in sections)
        {
            if (String.Equals(section.Name, "MachineRoots", StringComparison.OrdinalIgnoreCase))
                foreach (IniEntry entry in section.Entries)
                    MachineRoots.Add(new MachineRootEntry { Name = entry.Key, DirectoryPath = entry.Value, Original = entry });
            if (!section.Name.StartsWith("Post ", StringComparison.OrdinalIgnoreCase)) continue;
            Posts.Add(new PostPathEntry { Name = section.Name.Substring(5).Trim(),
                Tcl = Value(section, "Tcl"), Def = Value(section, "Def"),
                Extension = section.Find("Extension") == null ? null : Value(section, "Extension"), Original = section });
        }
    }

    internal string UniqueMachineRootName(string name)
    {
        if (String.IsNullOrWhiteSpace(name)) name = "\u041F\u0430\u043F\u043A\u0430 \u0441\u0442\u0430\u043D\u043A\u043E\u0432";
        string result = name; int suffix = 2;
        while (MachineRoots.Exists(delegate(MachineRootEntry p) { return String.Equals(p.Name.Trim(), result, StringComparison.OrdinalIgnoreCase); }))
            result = name + "_" + (suffix++).ToString(CultureInfo.InvariantCulture);
        return result;
    }

    internal string BuildMachineRootsText(Func<string, string> environment)
    {
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MachineRootEntry root in MachineRoots)
        {
            root.Name = root.Name.Trim(); root.DirectoryPath = root.DirectoryPath.Trim();
            if (root.DirectoryPath.Length >= 2 && root.DirectoryPath.StartsWith("\"") && root.DirectoryPath.EndsWith("\""))
                root.DirectoryPath = root.DirectoryPath.Substring(1, root.DirectoryPath.Length - 2).Trim();
            CheckText(root.Name, "\u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0435 \u043F\u0430\u043F\u043A\u0438 \u0441\u0442\u0430\u043D\u043A\u043E\u0432", true);
            if (root.Name.IndexOf('=') >= 0 || root.Name.StartsWith(";") || root.Name.StartsWith("#"))
                throw new ArgumentException("\u041D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u043E\u0435 \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0435 \u043F\u0430\u043F\u043A\u0438 \u0441\u0442\u0430\u043D\u043A\u043E\u0432: " + root.Name);
            CheckText(root.DirectoryPath, "\u043F\u0443\u0442\u044C \u043A \u043F\u0430\u043F\u043A\u0435 \u00AB" + root.Name + "\u00BB", false);
            if (!names.Add(root.Name)) throw new ArgumentException("\u041F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0435 \u00AB" + root.Name + "\u00BB.");
            // Keep an unchanged offline root; validate newly chosen paths without creating files.
            if (root.Original == null || root.DirectoryPath != root.Original.Value)
            {
                string resolved = RouterConfig.ResolvePath(root.DirectoryPath, IOPath.GetDirectoryName(Path), environment);
                if (resolved.Length == 0) throw new ArgumentException("\u0423\u043A\u0430\u0436\u0438\u0442\u0435 \u043F\u0443\u0442\u044C \u043A \u043F\u0430\u043F\u043A\u0435.");
            }
        }
        if (originalBytes == null && MachineRoots.Count == 0) throw new ArgumentException("\u0414\u043E\u0431\u0430\u0432\u044C\u0442\u0435 \u043F\u0430\u043F\u043A\u0443 \u0441\u043E \u0441\u0442\u0430\u043D\u043A\u0430\u043C\u0438 \u043F\u0435\u0440\u0435\u0434 \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u0435\u043C.");
        List<string> lines = new List<string>();
        foreach (Match line in Regex.Matches(originalText, @"[^\r\n]*(?:\r\n|\r|\n|$)"))
            if (line.Length > 0) lines.Add(line.Value);
        IniSection section = sections.Find(delegate(IniSection s) { return String.Equals(s.Name, "MachineRoots", StringComparison.OrdinalIgnoreCase); });
        Dictionary<int, string> edits = new Dictionary<int, string>();
        int insertion = lines.Count;
        if (section != null)
        {
            int index = sections.IndexOf(section);
            if (index + 1 < sections.Count) insertion = sections[index + 1].Line - 1;
            foreach (IniEntry entry in section.Entries)
            {
                MachineRootEntry draft = MachineRoots.Find(delegate(MachineRootEntry p) { return p.Original == entry; });
                if (draft == null) { edits[entry.Line - 1] = ""; continue; }
                if (draft.Name == entry.Key && draft.DirectoryPath == entry.Value) continue;
                string oldLine = lines[entry.Line - 1];
                string prefix = draft.Name == entry.Key ? oldLine.Substring(0, oldLine.IndexOf('=') + 1) : draft.Name + "=";
                edits[entry.Line - 1] = ReplaceLine(oldLine, prefix + draft.DirectoryPath);
            }
        }
        StringBuilder added = new StringBuilder();
        foreach (MachineRootEntry root in MachineRoots)
            if (root.Original == null) added.Append(root.Name + "=" + root.DirectoryPath + newline);
        StringBuilder result = new StringBuilder();
        for (int i = 0; i <= lines.Count; i++)
        {
            if (i == insertion && added.Length > 0)
            {
                EnsureLineEnd(result);
                if (section == null) result.Append(newline + "[MachineRoots]" + newline);
                result.Append(added);
            }
            if (i < lines.Count) { string edit; result.Append(edits.TryGetValue(i, out edit) ? edit : lines[i]); }
        }
        string text = result.ToString();
        RouterConfig candidate = RouterConfig.Parse(text, Path, environment);
        MachineScan check = new MachineScan(candidate);
        check.Wait();
        foreach (MachineRootEntry root in MachineRoots)
            if (root.Original == null || root.DirectoryPath != root.Original.Value)
                check.RequireRoot(RouterConfig.ResolvePath(root.DirectoryPath, IOPath.GetDirectoryName(Path), environment));
        List<string> ignored;
        check.Results(null, out ignored);
        UpdatedConfig = candidate;
        return text;
    }

    internal void SaveMachineRoots(Func<string, string> environment)
    { SaveText(BuildMachineRootsText(environment)); }

    private static string Value(IniSection section, string key)
    { IniEntry entry = section.Find(key); return entry == null ? "" : entry.Value; }

    internal string UniqueName(string name)
    {
        string result = name; int suffix = 2;
        while (Posts.Exists(delegate(PostPathEntry p) { return String.Equals(p.Name.Trim(), result, StringComparison.OrdinalIgnoreCase); }))
            result = name + "_" + (suffix++).ToString(CultureInfo.InvariantCulture);
        return result;
    }

    internal static string CompanionDef(string tcl)
    { string path = IOPath.ChangeExtension(tcl, ".def"); return File.Exists(path) ? path : ""; }

    private static void CheckText(string value, string description, bool name)
    {
        if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("\u0423\u043A\u0430\u0436\u0438\u0442\u0435 " + description + ".");
        foreach (char c in value)
            if (Char.IsControl(c) || c == '\uFEFF' || (name && (c == '[' || c == ']')))
                throw new ArgumentException("\u041D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u044B\u0439 \u0441\u0438\u043C\u0432\u043E\u043B: " + description + ".");
    }

    internal string BuildText(Func<string, string> environment)
    {
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PostPathEntry post in Posts)
        {
            post.Name = post.Name.Trim(); post.Tcl = post.Tcl.Trim(); post.Def = post.Def.Trim();
            CheckText(post.Name, "\u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0435 \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440\u0430", true);
            CheckText(post.Tcl, "TCL \u0434\u043B\u044F \u00AB" + post.Name + "\u00BB", false);
            CheckText(post.Def, "DEF \u0434\u043B\u044F \u00AB" + post.Name + "\u00BB", false);
            if (!names.Add(post.Name)) throw new ArgumentException("\u041F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F \u043D\u0430\u0437\u0432\u0430\u043D\u0438\u0435 \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440\u0430 \u00AB" + post.Name + "\u00BB.");
        }
        if (originalBytes == null && Posts.Count == 0) throw new ArgumentException("\u0414\u043E\u0431\u0430\u0432\u044C\u0442\u0435 \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440 \u043F\u0435\u0440\u0435\u0434 \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u0435\u043C.");
        List<string> lines = new List<string>();
        foreach (Match line in Regex.Matches(originalText, @"[^\r\n]*(?:\r\n|\r|\n|$)"))
            if (line.Length > 0) lines.Add(line.Value);
        Dictionary<int, string> edits = new Dictionary<int, string>();
        Dictionary<int, string> insertions = new Dictionary<int, string>();
        for (int s = 0; s < sections.Count; s++)
        {
            IniSection section = sections[s];
            if (!section.Name.StartsWith("Post ", StringComparison.OrdinalIgnoreCase)) continue;
            PostPathEntry draft = Posts.Find(delegate(PostPathEntry p) { return p.Original == section; });
            if (draft == null)
            {
                edits[section.Line - 1] = "";
                foreach (IniEntry entry in section.Entries) edits[entry.Line - 1] = "";
                continue;
            }
            if (draft.Name != section.Name.Substring(5).Trim())
                edits[section.Line - 1] = ReplaceLine(lines[section.Line - 1], "[Post " + draft.Name + "]");
            int end = s + 1 < sections.Count ? sections[s + 1].Line - 1 : lines.Count;
            UpdateValue(section, "Tcl", draft.Tcl, end, lines, edits, insertions);
            UpdateValue(section, "Def", draft.Def, end, lines, edits, insertions);
        }
        StringBuilder result = new StringBuilder();
        for (int i = 0; i <= lines.Count; i++)
        {
            string insertion;
            if (insertions.TryGetValue(i, out insertion)) { EnsureLineEnd(result); result.Append(insertion); }
            if (i < lines.Count) { string edit; result.Append(edits.TryGetValue(i, out edit) ? edit : lines[i]); }
        }
        foreach (PostPathEntry post in Posts)
        {
            if (post.Original != null) continue;
            EnsureLineEnd(result); result.Append(newline);
            result.Append("[Post " + post.Name + "]" + newline + "Tcl=" + post.Tcl + newline + "Def=" + post.Def + newline);
            if (post.Extension != null) result.Append("Extension=" + post.Extension + newline);
        }
        string text = result.ToString();
        RouterConfig candidate = RouterConfig.Parse(text, Path, environment);
        foreach (PostDefinition post in candidate.Posts) post.Validate();
        return text;
    }

    private void UpdateValue(IniSection section, string key, string value, int end, List<string> lines,
        Dictionary<int, string> edits, Dictionary<int, string> insertions)
    {
        IniEntry entry = section.Find(key);
        if (entry != null)
        {
            if (entry.Value == value) return;
            string line = lines[entry.Line - 1];
            edits[entry.Line - 1] = ReplaceLine(line, line.Substring(0, line.IndexOf('=') + 1) + value);
        }
        else
        {
            string before; insertions.TryGetValue(end, out before);
            insertions[end] = (before ?? "") + key + "=" + value + newline;
        }
    }
    private static string ReplaceLine(string original, string body)
    { return body + (original.EndsWith("\r\n") ? "\r\n" : original.EndsWith("\n") ? "\n" : original.EndsWith("\r") ? "\r" : ""); }
    private void EnsureLineEnd(StringBuilder text)
    { if (text.Length > 0 && text[text.Length - 1] != '\r' && text[text.Length - 1] != '\n') text.Append(newline); }
    private static bool Same(byte[] left, byte[] right)
    {
        if (left == null || right == null) return left == right;
        if (left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
        return true;
    }

    internal void Save(Func<string, string> environment)
    { SaveText(BuildText(environment)); }

    private void SaveText(string text)
    {
        byte[] preamble = encoding.GetPreamble(), body = encoding.GetBytes(text);
        byte[] bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length); Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        if (Same(bytes, originalBytes))
        {
            if (!Same(File.ReadAllBytes(Path), originalBytes))
                throw new IOException("INI \u0438\u0437\u043C\u0435\u043D\u0451\u043D \u0434\u0440\u0443\u0433\u0438\u043C \u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u043C. \u0417\u0430\u043A\u0440\u043E\u0439\u0442\u0435 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0438 \u0438 \u043E\u0442\u043A\u0440\u043E\u0439\u0442\u0435 \u0438\u0445 \u0441\u043D\u043E\u0432\u0430.");
            return;
        }
        if (File.Exists(Path) && (File.GetAttributes(Path) & FileAttributes.ReadOnly) != 0)
            throw new IOException("INI \u0434\u043E\u0441\u0442\u0443\u043F\u0435\u043D \u0442\u043E\u043B\u044C\u043A\u043E \u0434\u043B\u044F \u0447\u0442\u0435\u043D\u0438\u044F. \u0420\u0430\u0437\u0440\u0435\u0448\u0438\u0442\u0435 \u0437\u0430\u043F\u0438\u0441\u044C \u0432 \u0444\u0430\u0439\u043B:\n" + Path);
        // No sidecar, backup or temporary file: validate first, then write this INI under an exclusive writer lock.
        bool created = false;
        try
        {
            using (FileStream stream = new FileStream(Path, originalBytes == null ? FileMode.CreateNew : FileMode.Open,
                FileAccess.ReadWrite, FileShare.Read))
            {
                created = originalBytes == null;
                byte[] current = new byte[checked((int)stream.Length)]; int read = 0;
                while (read < current.Length) { int n = stream.Read(current, read, current.Length - read); if (n == 0) throw new EndOfStreamException(); read += n; }
                if (originalBytes != null && !Same(current, originalBytes))
                    throw new IOException("INI \u0438\u0437\u043C\u0435\u043D\u0451\u043D \u0434\u0440\u0443\u0433\u0438\u043C \u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u043C. \u0417\u0430\u043A\u0440\u043E\u0439\u0442\u0435 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0438, \u043D\u0430\u0436\u043C\u0438\u0442\u0435 \u00AB\u041E\u0431\u043D\u043E\u0432\u0438\u0442\u044C\u00BB \u0438 \u043E\u0442\u043A\u0440\u043E\u0439\u0442\u0435 \u0438\u0445 \u0441\u043D\u043E\u0432\u0430.");
                try
                {
                    stream.Position = 0; stream.Write(bytes, 0, bytes.Length); stream.SetLength(bytes.Length); stream.Flush(true);
                }
                catch (Exception writeError)
                {
                    try { stream.Position = 0; stream.Write(current, 0, current.Length); stream.SetLength(current.Length); stream.Flush(true); }
                    catch (Exception restoreError) { throw new IOException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0437\u0430\u043F\u0438\u0441\u0430\u0442\u044C \u0438 \u0432\u043E\u0441\u0441\u0442\u0430\u043D\u043E\u0432\u0438\u0442\u044C INI:\n" + Path, new AggregateException(writeError, restoreError)); }
                    throw;
                }
            }
        }
        catch
        {
            if (created) { try { File.Delete(Path); } catch { } }
            throw;
        }
    }
}

public sealed class IniEntry
{
    public string Key;
    public string Value;
    public int Line;
    public IniEntry(string key, string value, int line) { Key = key; Value = value; Line = line; }
}

public sealed class IniSection
{
    public string Name;
    public int Line;
    public readonly List<IniEntry> Entries = new List<IniEntry>();
    public IniSection(string name, int line) { Name = name; Line = line; }
    public IniEntry Find(string key)
    {
        foreach (IniEntry entry in Entries)
            if (String.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase)) return entry;
        return null;
    }
}

public static class IniReader
{
    public static List<IniSection> Read(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D \u0444\u0430\u0439\u043B \u043D\u0430\u0441\u0442\u0440\u043E\u0435\u043A. \u041F\u043E\u043B\u043E\u0436\u0438\u0442\u0435 INI \u0440\u044F\u0434\u043E\u043C \u0441\u043E \u0441\u043A\u0440\u0438\u043F\u0442\u043E\u043C:\u000A" + path);
        byte[] bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            if (bytes.Length >= 2 && bytes[0] == 255 && bytes[1] == 254)
                text = new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.Length >= 2 && bytes[0] == 254 && bytes[1] == 255)
                text = new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2);
            else text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        { throw new FormatException("\u0421\u043E\u0445\u0440\u0430\u043D\u0438\u0442\u0435 INI \u0432 \u043A\u043E\u0434\u0438\u0440\u043E\u0432\u043A\u0435 UTF-8 \u0438\u043B\u0438 UTF-16 \u0441 BOM:\u000A" + path); }
        return Parse(text, path);
    }

    public static List<IniSection> Parse(string text, string path)
    {
        List<IniSection> sections = new List<IniSection>();
        IniSection current = null;
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim().TrimStart('\uFEFF');
            int number = i + 1;
            if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
            if (line[0] == '[')
            {
                if (!line.EndsWith("]")) throw Error(path, number, "\u041D\u0435\u0437\u0430\u043A\u0440\u044B\u0442\u0430\u044F \u0441\u0435\u043A\u0446\u0438\u044F [\u0438\u043C\u044F].");
                string name = line.Substring(1, line.Length - 2).Trim();
                if (name.Length == 0 || name.IndexOfAny(new char[] { '[', ']', '\0' }) >= 0)
                    throw Error(path, number, "\u041D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u043E\u0435 \u0438\u043C\u044F \u0441\u0435\u043A\u0446\u0438\u0438.");
                foreach (IniSection section in sections)
                    if (String.Equals(section.Name, name, StringComparison.OrdinalIgnoreCase))
                        throw Error(path, number, "\u041F\u043E\u0432\u0442\u043E\u0440\u043D\u0430\u044F \u0441\u0435\u043A\u0446\u0438\u044F [" + name + "].");
                current = new IniSection(name, number);
                sections.Add(current);
                continue;
            }
            int equals = line.IndexOf('=');
            if (current == null || equals <= 0)
                throw Error(path, number, "\u041E\u0436\u0438\u0434\u0430\u0435\u0442\u0441\u044F \u0441\u0442\u0440\u043E\u043A\u0430 \u043A\u043B\u044E\u0447=\u0437\u043D\u0430\u0447\u0435\u043D\u0438\u0435 \u0432\u043D\u0443\u0442\u0440\u0438 \u0441\u0435\u043A\u0446\u0438\u0438.");
            string key = line.Substring(0, equals).Trim();
            if (key.Length == 0 || key.IndexOfAny(new char[] { '[', ']', '\0' }) >= 0)
                throw Error(path, number, "\u041D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u043E\u0435 \u0438\u043C\u044F \u043F\u0430\u0440\u0430\u043C\u0435\u0442\u0440\u0430.");
            if (current.Find(key) != null) throw Error(path, number, "\u041F\u043E\u0432\u0442\u043E\u0440\u043D\u044B\u0439 \u043F\u0430\u0440\u0430\u043C\u0435\u0442\u0440 " + key + ".");
            string value = line.Substring(equals + 1).Trim();
            if (value.StartsWith("\"") || value.EndsWith("\""))
            {
                if (value.Length < 2 || !value.StartsWith("\"") || !value.EndsWith("\""))
                    throw Error(path, number, "\u041D\u0435\u0437\u0430\u043A\u0440\u044B\u0442\u0430\u044F \u043A\u0430\u0432\u044B\u0447\u043A\u0430 \u0432 \u0437\u043D\u0430\u0447\u0435\u043D\u0438\u0438.");
                value = value.Substring(1, value.Length - 2);
            }
            if (value.IndexOf('\0') >= 0) throw Error(path, number, "\u041D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u044B\u0439 \u043D\u0443\u043B\u0435\u0432\u043E\u0439 \u0441\u0438\u043C\u0432\u043E\u043B.");
            current.Entries.Add(new IniEntry(key, value, number));
        }
        return sections;
    }

    public static FormatException Error(string path, int line, string message)
    { return new FormatException("INI, \u0441\u0442\u0440\u043E\u043A\u0430 " + line.ToString(CultureInfo.InvariantCulture) + ": " + message + "\n" + path); }
}

// Read-only discovery: no WMI, PowerShell, elevation or probe files.
internal interface IExternalDriveProbe
{
    string[] GetRoots();
    ExternalDriveInfo Read(string root);
}

// Keep these values local: NX may not reference System.IO.FileSystem.DriveInfo.
internal enum ExternalDriveKind
{
    Unknown = 0, NoRootDirectory = 1, Removable = 2, Fixed = 3,
    Network = 4, CDRom = 5, Ram = 6
}

internal sealed class ExternalDriveInfo
{
    internal string Root, Label = "", VolumeId = "";
    internal uint Serial;
    internal ExternalDriveKind Type;
    internal int Bus = -1;
    internal bool Ready, SystemVolume, ReadOnly;
    internal long FreeBytes, TotalBytes;

    internal bool IsExternal
    {
        get
        {
            if (SystemVolume || (Type != ExternalDriveKind.Removable && Type != ExternalDriveKind.Fixed)) return false;
            // USB SSD/HDD can report Fixed; ExternalDriveKind alone is insufficient.
            return Type == ExternalDriveKind.Removable || Bus == 7 || Bus == 4 || Bus == 12 || Bus == 13;
        }
    }
    internal string Caption
    {
        get { return (String.IsNullOrWhiteSpace(Label) ? "\u0411\u0435\u0437 \u043C\u0435\u0442\u043A\u0438" : Label.Trim()) + " (" + Root.Substring(0, 2) + ")"; }
    }
    internal string Details
    {
        get
        {
            return Caption + "\n\u0421\u0432\u043E\u0431\u043E\u0434\u043D\u043E " + SizeText(FreeBytes) + " \u0438\u0437 " + SizeText(TotalBytes) +
                (ReadOnly ? "\n\u0422\u043E\u043B\u044C\u043A\u043E \u0447\u0442\u0435\u043D\u0438\u0435" : "");
        }
    }
    private static string SizeText(long bytes)
    {
        if (bytes >= 1024L * 1024L * 1024L)
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.#", CultureInfo.CurrentCulture) + " \u0413\u0411";
        return (Math.Max(0, bytes) / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.CurrentCulture) + " \u041C\u0411";
    }
}

internal static class ExternalDrives
{
    internal static List<ExternalDriveInfo> Scan(IExternalDriveProbe probe, out List<string> warnings)
    {
        warnings = new List<string>();
        List<ExternalDriveInfo> drives = new List<ExternalDriveInfo>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in probe.GetRoots())
        {
            if (!seen.Add(root)) continue;
            try
            {
                ExternalDriveInfo info = probe.Read(root);
                if (info != null && info.IsExternal && info.Ready && info.VolumeId.Length > 0) drives.Add(info);
            }
            catch (Exception ex) { warnings.Add(root + " \u2014 " + ex.Message); }
        }
        drives.Sort(delegate(ExternalDriveInfo a, ExternalDriveInfo b) { return StringComparer.OrdinalIgnoreCase.Compare(a.Root, b.Root); });
        return drives;
    }
}

internal sealed class ExternalDriveSelection
{
    private readonly IExternalDriveProbe probe;
    private readonly string volumeId;
    private readonly uint serial;
    internal readonly string Root, Caption;

    internal ExternalDriveSelection(ExternalDriveInfo info, IExternalDriveProbe source)
    {
        if (info == null || !info.IsExternal || !info.Ready || String.IsNullOrEmpty(info.VolumeId))
            throw new IOException("\u0412\u043D\u0435\u0448\u043D\u0438\u0439 \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u044C \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u0435\u043D. \u041E\u0431\u043D\u043E\u0432\u0438\u0442\u0435 \u0441\u043F\u0438\u0441\u043E\u043A \u0438 \u0432\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u044C \u0441\u043D\u043E\u0432\u0430.");
        probe = source; Root = info.Root; Caption = info.Caption; volumeId = info.VolumeId; serial = info.Serial;
        EnsurePresent();
    }
    internal void EnsurePresent()
    {
        ExternalDriveInfo current;
        try { current = probe.Read(Root); }
        catch (Exception ex) { throw new IOException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0432\u0435\u0440\u0438\u0442\u044C \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0439 \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u044C " + Caption + ".\n" + ex.Message, ex); }
        if (current == null || !current.IsExternal || !current.Ready ||
            !String.Equals(current.Root, Root, StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(current.VolumeId, volumeId, StringComparison.OrdinalIgnoreCase) || current.Serial != serial)
            throw new IOException("\u041D\u043E\u0441\u0438\u0442\u0435\u043B\u044C " + Caption + " \u043E\u0442\u043A\u043B\u044E\u0447\u0451\u043D \u0438\u043B\u0438 \u0437\u0430\u043C\u0435\u043D\u0451\u043D. \u0412\u044B\u0432\u043E\u0434 \u043E\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D. \u041F\u043E\u0434\u043A\u043B\u044E\u0447\u0438\u0442\u0435 \u043D\u0443\u0436\u043D\u044B\u0439 \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u044C \u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A.");
        if (current.ReadOnly) throw new IOException("\u041D\u043E\u0441\u0438\u0442\u0435\u043B\u044C " + Caption + " \u0434\u043E\u0441\u0442\u0443\u043F\u0435\u043D \u0442\u043E\u043B\u044C\u043A\u043E \u0434\u043B\u044F \u0447\u0442\u0435\u043D\u0438\u044F.");
    }
}

internal sealed class WindowsExternalDriveProbe : IExternalDriveProbe
{
    public string[] GetRoots()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            throw new PlatformNotSupportedException("\u041F\u043E\u0438\u0441\u043A \u0432\u043D\u0435\u0448\u043D\u0438\u0445 \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u0435\u0439 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F \u0432 Windows.");
        uint mask = GetLogicalDrives();
        if (mask == 0) throw NativeError("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u043E\u043B\u0443\u0447\u0438\u0442\u044C \u0441\u043F\u0438\u0441\u043E\u043A \u0434\u0438\u0441\u043A\u043E\u0432 Windows.");
        return RootsFromMask(mask);
    }
    internal static string[] RootsFromMask(uint mask)
    {
        List<string> roots = new List<string>();
        for (int i = 0; i < 26; i++)
            if ((mask & (1U << i)) != 0) roots.Add(((char)('A' + i)).ToString() + @":\");
        return roots.ToArray();
    }
    public ExternalDriveInfo Read(string root)
    {
        if (root == null || !Regex.IsMatch(root, @"\A[A-Za-z]:\\\z")) return null;
        // Avoid system "insert disk" popups for empty card readers or unplugged media.
        // Change only this thread and restore its exact mode on every exit.
        uint previousMode;
        if (!SetThreadErrorMode(GetThreadErrorMode() | 1U, out previousMode))
            throw NativeError("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043D\u0430\u0447\u0430\u0442\u044C \u043F\u0440\u043E\u0432\u0435\u0440\u043A\u0443 \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u044F.");
        try { return ReadCore(root); }
        finally { uint ignored; SetThreadErrorMode(previousMode, out ignored); }
    }
    private static ExternalDriveInfo ReadCore(string root)
    {
        ExternalDriveInfo info = new ExternalDriveInfo();
        info.Root = root; info.Type = (ExternalDriveKind)GetDriveTypeW(root);
        info.SystemVolume = String.Equals(root, IOPath.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
        if (info.SystemVolume || (info.Type != ExternalDriveKind.Fixed && info.Type != ExternalDriveKind.Removable)) return info;
        ulong available, total, totalFree;
        info.Ready = GetDiskFreeSpaceExW(root, out available, out total, out totalFree);
        if (!info.Ready) return info;
        info.Bus = ReadBus(root);
        if (!info.IsExternal) return info;
        // Capture identity on both sides of the metadata reads, in case a letter was reassigned.
        string before = VolumeId(root);
        StringBuilder label = new StringBuilder(261), fileSystem = new StringBuilder(261);
        uint maxComponent, flags, serial;
        if (!GetVolumeInformationW(root, label, (uint)label.Capacity, out serial, out maxComponent, out flags,
            fileSystem, (uint)fileSystem.Capacity)) throw NativeError("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C \u0441\u0432\u0435\u0434\u0435\u043D\u0438\u044F \u043E \u043D\u043E\u0441\u0438\u0442\u0435\u043B\u0435.");
        info.Label = label.ToString(); info.Serial = serial; info.ReadOnly = (flags & 0x00080000U) != 0;
        info.FreeBytes = checked((long)available); info.TotalBytes = checked((long)total);
        info.VolumeId = VolumeId(root);
        if (!String.Equals(before, info.VolumeId, StringComparison.OrdinalIgnoreCase))
            throw new IOException("\u041D\u043E\u0441\u0438\u0442\u0435\u043B\u044C \u0438\u0437\u043C\u0435\u043D\u0438\u043B\u0441\u044F \u0432\u043E \u0432\u0440\u0435\u043C\u044F \u0447\u0442\u0435\u043D\u0438\u044F. \u041E\u0431\u043D\u043E\u0432\u0438\u0442\u0435 \u0441\u043F\u0438\u0441\u043E\u043A.");
        return info;
    }
    private static string VolumeId(string root)
    {
        StringBuilder name = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPointW(root, name, (uint)name.Capacity))
            throw NativeError("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043E\u043F\u0440\u0435\u0434\u0435\u043B\u0438\u0442\u044C \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0439 \u0442\u043E\u043C.");
        return name.ToString();
    }
    private static IOException NativeError(string message)
    {
        int error = Marshal.GetLastWin32Error();
        return new IOException(message + " \u041A\u043E\u0434 Windows: " + error.ToString(CultureInfo.InvariantCulture) + ".");
    }
    private static int ReadBus(string root)
    {
        // A zero-access volume handle is enough for IOCTL_STORAGE_QUERY_PROPERTY.
        IntPtr handle = CreateFileW(@"\\.\" + root.Substring(0, 2), 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1)) return -1;
        try
        {
            byte[] query = new byte[12], header = new byte[8]; uint returned;
            // StorageDeviceProperty = 0; PropertyStandardQuery = 0.
            if (!DeviceIoControl(handle, 0x002D1400, query, query.Length, header, header.Length, out returned, IntPtr.Zero) || returned < 8) return -1;
            uint size = BitConverter.ToUInt32(header, 4);
            if (size < 36 || size > 65536) return -1;
            byte[] descriptor = new byte[(int)size];
            if (!DeviceIoControl(handle, 0x002D1400, query, query.Length, descriptor, descriptor.Length, out returned, IntPtr.Zero) || returned < 36) return -1;
            // STORAGE_DEVICE_DESCRIPTOR.BusType is a 32-bit enum at byte offset 28.
            return BitConverter.ToInt32(descriptor, 28);
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetLogicalDrives();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string root, out ulong available, out ulong total, out ulong totalFree);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetThreadErrorMode();
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadErrorMode(uint mode, out uint previousMode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[] input, int inputSize,
        [Out] byte[] output, int outputSize, out uint bytesReturned, IntPtr overlapped);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(string root, StringBuilder label, uint labelSize,
        out uint serial, out uint maxComponent, out uint flags, StringBuilder fileSystem, uint fileSystemSize);
}


// One initial deadline for all sources. Retry unavailable sources while the picker is open. Workers only read directory metadata.
// Results are published under a lock. Late results never reach UI or preferences.
internal sealed class MachineScan
{
    internal const int Limit = 3000;
    private sealed class Source
    {
        internal string Path, Name, Key;
        internal bool Root;
        internal string[] Found;
        internal string Failure;
        internal bool Attempted;
        internal int Running, LastStart;
        internal HashSet<string> Missing;
        internal int LastEnd;
    }
    private readonly List<Source> items = new List<Source>();
    private readonly object sync = new object();
    private readonly int started;
    private readonly bool prefix;
    private int busy, revision, shown = -1;
    private volatile bool closed;
    private bool late;
    private readonly Func<string,List<string>> list;
    private readonly Func<string,bool> exists;
    internal MachineScan(RouterConfig config) : this(config, null, Directory.Exists) {}
    internal MachineScan(RouterConfig config, Func<string,List<string>> list, Func<string,bool> exists)
    {
        this.list = list; this.exists = exists;
        prefix = config.MachineRoots.Count > 1;
        foreach (MachineTarget target in config.ExplicitMachines) Add(target, false, config.FilePath);
        foreach (MachineTarget root in config.MachineRoots) Add(root, true, config.FilePath);
        started = Environment.TickCount;
        Schedule(false);
    }
    private void Add(MachineTarget t, bool root, string file)
    {
        string key = (root ? "R" : "M") + "\0" + file + "\0" + t.DirectoryPath;
        items.Add(new Source { Path = t.DirectoryPath, Name = t.Name, Root = root,
            Key = Convert.ToBase64String(Encoding.UTF8.GetBytes(key.ToUpperInvariant())).TrimEnd('=').Replace('+','-').Replace('/','_') });
    }
    private int Elapsed { get { return unchecked(Environment.TickCount - started); } }
    private void Schedule(bool repeat)
    {
        lock (sync)
        {
            if (closed) return;
            foreach (Source s in items)
            {
                if (busy >= 8) break;
                if (s.Running >= 2 || (s.Running == 1 && (!repeat || unchecked(Environment.TickCount - s.LastStart) < Limit))) continue;
                if ((s.Found != null && s.Missing == null) || (s.Attempted && (!repeat ||
                    unchecked(Environment.TickCount - s.LastEnd) < 1000))) continue;
                // Overlapping retries must not reset the age of a still-blocked first request.
                if (s.Running == 0) s.LastStart = Environment.TickCount;
                s.Running++; busy++;
                try
                {
                    System.Threading.Thread worker = new System.Threading.Thread(Probe);
                    worker.IsBackground = true;
                    if (System.Threading.ExecutionContext.IsFlowSuppressed()) worker.Start(s);
                    else using (System.Threading.ExecutionContext.SuppressFlow()) worker.Start(s);
                }
                catch { s.Running--; busy--; throw; }
            }
        }
    }
    // An active query owns only its directory strings. Never let an SMB wait
    // keep an NX ExecutionContext or a menu controller alive after dismissal.
    private readonly HashSet<IntPtr> querying = new HashSet<IntPtr>();
    [DllImport("kernel32.dll", ExactSpelling=true)] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", ExactSpelling=true)] private static extern IntPtr OpenThread(uint rights, bool inherit, uint id);
    [DllImport("kernel32.dll", ExactSpelling=true)] private static extern bool CancelSynchronousIo(IntPtr thread);
    [DllImport("kernel32.dll", ExactSpelling=true)] private static extern bool CloseHandle(IntPtr handle);
    private void Probe(object state)
    {
        IntPtr thread = IntPtr.Zero;
        lock (sync)
        {
            if (closed) return;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                thread = OpenThread(1, false, GetCurrentThreadId());
                if (thread != IntPtr.Zero) querying.Add(thread);
            }
        }
        try { ReadSource(state); }
        finally
        {
            lock (sync)
            {
                if (thread != IntPtr.Zero)
                {
                    querying.Remove(thread);
                    CloseHandle(thread);
                }
                System.Threading.Monitor.PulseAll(sync);
            }
        }
    }
    internal void Stop()
    {
        lock (sync)
        {
            closed = true;
            System.Threading.Monitor.PulseAll(sync);
            // Only request cancellation on our own live workers. A provider
            // may take time to unwind, so never wait for the network on exit.
            int begin = Environment.TickCount;
            while (querying.Count != 0)
            {
                foreach (IntPtr thread in querying) CancelSynchronousIo(thread);
                if (unchecked(Environment.TickCount - begin) >= 80) break;
                System.Threading.Monitor.Wait(sync, 10);
            }
        }
    }

    private void ReadSource(object state)
    {
        Source source = (Source)state;
        string[] result = null;
        HashSet<string> missing = null;
        string error = null;
        try
        {
            lock (sync) { if (closed) return; }
            if (source.Root)
            {
                List<string> numbers = list != null ? list(source.Path) : PostFiles.Machines(source.Path, delegate { return closed; });
                foreach (string number in numbers)
                {
                    lock (sync) { if (closed) return; }
                    if (!exists(IOPath.Combine(source.Path, number)))
                    {
                        if (missing == null) missing = new HashSet<string>(StringComparer.Ordinal);
                        missing.Add(number);
                    }
                }
                result = numbers.ToArray();
            }
            else if (exists(source.Path)) result = new string[] { "*" };
            else error = "\u041D\u0435\u0442 \u0434\u043E\u0441\u0442\u0443\u043F\u0430 \u043A \u043F\u0430\u043F\u043A\u0435 " + source.Path;
        }
        catch (Exception ex) { error = source.Path + "\n" + ex.Message; }
        lock (sync)
        {
            if (closed) return;
            source.Running--; busy--; source.LastEnd = Environment.TickCount;
            if (source.Found != null && source.Missing == null) return;
            if (!source.Attempted || (result == null) != (source.Found == null) ||
                (result != null && (String.Join(",", result) != String.Join(",", source.Found) ||
                 missing == null || !missing.SetEquals(source.Missing)))) revision++;
            source.Missing = result == null ? null : missing;
            source.Attempted = true; source.Found = result; source.Failure = error;
            System.Threading.Monitor.PulseAll(sync);
        }
    }
    internal bool Pending
    { get { lock (sync) return !closed && items.Exists(delegate(Source s) { return s.Found == null || s.Missing != null; }); } }
    internal bool Poll()
    {
        Schedule(true);
        lock (sync)
        {
            if (closed) return false;
            if (!late && Elapsed >= Limit) { late = true; revision++; }
            if (shown == revision) return false;
            shown = revision;
            return true;
        }
    }

    // One-shot checks for explicit user actions, never on the recurring UI timer.
    internal void Wait()
    {
        lock (sync)
        {
            while (!closed)
            {
                int remaining = Limit - Elapsed;
                if (remaining <= 0) break;
                Schedule(false);
                if (busy == 0) break;
                System.Threading.Monitor.Wait(sync, remaining);
            }
            Stop();
        }
    }

    internal void RequireRoot(string path)
    {
        foreach (Source s in items)
            if (s.Root && String.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase) && s.Found == null)
                throw new IOException(s.Failure ?? "\u0417\u0430 3 \u0441\u0435\u043A\u0443\u043D\u0434\u044B \u043D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u043E\u043B\u0443\u0447\u0438\u0442\u044C \u0434\u043E\u0441\u0442\u0443\u043F \u043A \u043F\u0430\u043F\u043A\u0435:\n" + path);
    }
    internal List<MachineTarget> Results(RouterPreferences preferences, out List<string> warnings)
    {
        List<Source> view = new List<Source>();
        lock (sync)
        {
            foreach (Source s in items) view.Add(new Source { Path=s.Path, Name=s.Name, Root=s.Root,
                Key=s.Key, Found=s.Found, Failure=s.Failure, Missing=s.Missing });
        }
        warnings = new List<string>();
        List<MachineTarget> machines = new List<MachineTarget>();
        HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string,string> snapshot = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (Source source in view)
        {
            bool offline = source.Found == null;
            string[] numbers = source.Found;
            if (offline)
            {
                warnings.Add(source.Failure ?? "\u041D\u0435\u0442 \u043E\u0442\u0432\u0435\u0442\u0430 \u0437\u0430 3 \u0441\u0435\u043A\u0443\u043D\u0434\u044B: " + source.Path);
                string saved;
                if (preferences == null || !preferences.MachineCache.TryGetValue(source.Key, out saved)) continue;
                numbers = saved.Split(',');
                // Only known numeric leaves (or an explicit availability marker) can be restored.
                if (source.Root ? Array.Exists(numbers, delegate(string n) { return !Regex.IsMatch(n, @"\A[0-9]+\z"); }) : saved != "*") continue;
            }
            if (numbers.Length > 0) snapshot[source.Key] = String.Join(",", numbers);
            if (offline && !late) continue;
            foreach (string number in numbers)
            {
                bool unavailable = offline || (source.Missing != null && source.Missing.Contains(number));
                if (unavailable && !late) continue;
                string name = source.Root ? (prefix ? source.Name + " \u2014 " : "") + number : source.Name;
                string path = source.Root ? IOPath.Combine(source.Path, number) : source.Path;
                string full = IOPath.GetFullPath(path).TrimEnd(new char[]{'\\','/'});
                if (!paths.Add(full)) continue;
                if (!names.Add(name)) throw new FormatException("\u041E\u0434\u0438\u043D\u0430\u043A\u043E\u0432\u0430\u044F \u043F\u043E\u0434\u043F\u0438\u0441\u044C \u0443 \u0440\u0430\u0437\u043D\u044B\u0445 \u043F\u0430\u043F\u043E\u043A \u0441\u0442\u0430\u043D\u043A\u043E\u0432: " + name);
                machines.Add(new MachineTarget(name, path) { Offline = unavailable });
            }
        }
        if (preferences != null && view.Exists(delegate(Source x) { return x.Found != null; }))
        {
            try { preferences.RememberMachines(snapshot); }
            catch (Exception ex) { warnings.Add("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0437\u0430\u043F\u043E\u043C\u043D\u0438\u0442\u044C \u0441\u043F\u0438\u0441\u043E\u043A \u0441\u0442\u0430\u043D\u043A\u043E\u0432: " + ex.Message); }
        }
        return machines;
    }
    internal static bool Accessible(string path)
    {
        RouterConfig config = new RouterConfig();
        config.ExplicitMachines.Add(new MachineTarget("", path));
        MachineScan scan = new MachineScan(config);
        scan.Wait();
        return scan.items[0].Found != null;
    }
}




public sealed class MachineTarget
{
    public string Name;
    public string DirectoryPath;
    internal bool Offline;
    public MachineTarget(string name, string directory) { Name = name; DirectoryPath = directory; }
}

public sealed class RouterConfig
{
    public const string IniFileName = "NX_Postprocess_To_Machine.ini";
    public string FilePath;
    public string DefaultExtension = ".nc";
    public FanucBinMode BinMode = FanucBinMode.Off;
    public int BinSizeMB = 8;
    // auto = installed NX catalog; empty = only explicit [Post name] sections.
    public string PostList = "auto";
    public readonly List<MachineTarget> MachineRoots = new List<MachineTarget>();
    public readonly List<MachineTarget> ExplicitMachines = new List<MachineTarget>();
    public readonly List<PostDefinition> Posts = new List<PostDefinition>();

    public static string ForJournal(string journalPath)
    {
        if (String.IsNullOrWhiteSpace(journalPath) || !IOPath.IsPathRooted(journalPath))
            throw new InvalidOperationException("NX \u043D\u0435 \u0441\u043E\u043E\u0431\u0449\u0438\u043B \u043F\u043E\u043B\u043D\u044B\u0439 \u043F\u0443\u0442\u044C \u0437\u0430\u043F\u0443\u0441\u043A\u0430\u0435\u043C\u043E\u0433\u043E \u0436\u0443\u0440\u043D\u0430\u043B\u0430. \u0417\u0430\u043F\u0443\u0441\u0442\u0438\u0442\u0435 CS-\u0444\u0430\u0439\u043B \u0447\u0435\u0440\u0435\u0437 \u00AB\u0412\u044B\u043F\u043E\u043B\u043D\u0438\u0442\u044C \u0436\u0443\u0440\u043D\u0430\u043B\u00BB.");
        return IOPath.Combine(IOPath.GetDirectoryName(IOPath.GetFullPath(journalPath)), IniFileName);
    }

    public static RouterConfig Load(string path, Func<string, string> environment)
    { return FromSections(IniReader.Read(IOPath.GetFullPath(path)), path, environment); }

    internal static RouterConfig Parse(string text, string path, Func<string, string> environment)
    { return FromSections(IniReader.Parse(text, path), path, environment); }

    private static RouterConfig FromSections(List<IniSection> sections, string path, Func<string, string> environment)
    {
        RouterConfig config = new RouterConfig();
        config.FilePath = IOPath.GetFullPath(path);
        string directory = IOPath.GetDirectoryName(config.FilePath);
        foreach (IniSection section in sections)
        {
            if (String.Equals(section.Name, "Settings", StringComparison.OrdinalIgnoreCase))
            {
                Allowed(section, path, new string[] { "ResultsRoot", "DefaultExtension", "PostList" });
                // Legacy ResultsRoot is accepted but ignored; reports are disabled.
                IniEntry value = section.Find("DefaultExtension");
                if (value != null) config.DefaultExtension = ReadExtension(value, path);
                value = section.Find("PostList");
                if (value != null) config.PostList = value.Value.Length == 0 ? "" :
                    (String.Equals(value.Value, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : Resolve(value, directory, environment, path));
            }
            else if (String.Equals(section.Name, "FanucBin", StringComparison.OrdinalIgnoreCase))
            {
                Allowed(section, path, new string[] { "Mode", "SizeMB" });
                IniEntry mode = section.Find("Mode"), size = section.Find("SizeMB");
                if (mode != null)
                {
                    if (String.Equals(mode.Value, "Off", StringComparison.OrdinalIgnoreCase)) config.BinMode = FanucBinMode.Off;
                    else if (String.Equals(mode.Value, "Merge", StringComparison.OrdinalIgnoreCase)) config.BinMode = FanucBinMode.Merge;
                    else if (String.Equals(mode.Value, "New", StringComparison.OrdinalIgnoreCase)) config.BinMode = FanucBinMode.New;
                    else throw IniReader.Error(path, mode.Line, "Mode: Off, Merge \u0438\u043B\u0438 New.");
                }
                if (size != null && (!Int32.TryParse(size.Value, NumberStyles.None, CultureInfo.InvariantCulture, out config.BinSizeMB) || config.BinSizeMB < 1 || config.BinSizeMB > 2048))
                    throw IniReader.Error(path, size.Line, "SizeMB \u0434\u043E\u043B\u0436\u0435\u043D \u0431\u044B\u0442\u044C \u0446\u0435\u043B\u044B\u043C \u0447\u0438\u0441\u043B\u043E\u043C \u043E\u0442 1 \u0434\u043E 2048.");
            }
            else if (String.Equals(section.Name, "MachineRoots", StringComparison.OrdinalIgnoreCase) ||
                     String.Equals(section.Name, "Machines", StringComparison.OrdinalIgnoreCase))
            {
                List<MachineTarget> targets = String.Equals(section.Name, "MachineRoots", StringComparison.OrdinalIgnoreCase) ?
                    config.MachineRoots : config.ExplicitMachines;
                foreach (IniEntry entry in section.Entries)
                    targets.Add(new MachineTarget(entry.Key, Resolve(entry, directory, environment, path)));
            }
            else if (section.Name.StartsWith("Post ", StringComparison.OrdinalIgnoreCase))
            {
                string name = section.Name.Substring(5).Trim();
                if (name.Length == 0) throw IniReader.Error(path, section.Line, "\u0423\u043A\u0430\u0436\u0438\u0442\u0435 \u0438\u043C\u044F: [Post FANUC_3_AXIS].");
                Allowed(section, path, new string[] { "Tcl", "Def", "Extension", "WorkOffsetProfile", "WorkOffsetG53Z" });
                IniEntry tcl = section.Find("Tcl"), def = section.Find("Def");
                if (tcl == null || def == null)
                    throw IniReader.Error(path, section.Line, "\u0414\u043B\u044F \u043F\u043E\u0441\u0442\u0430 \u00AB" + name + "\u00BB \u043D\u0443\u0436\u043D\u044B Tcl= \u0438 Def=.");
                PostDefinition post = new PostDefinition(name, Resolve(tcl, directory, environment, path), Resolve(def, directory, environment, path));
                if (!String.Equals(IOPath.GetExtension(post.EventFile), ".tcl", StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(IOPath.GetExtension(post.DefinitionFile), ".def", StringComparison.OrdinalIgnoreCase))
                    throw IniReader.Error(path, section.Line, "Tcl \u0434\u043E\u043B\u0436\u0435\u043D \u0443\u043A\u0430\u0437\u044B\u0432\u0430\u0442\u044C \u043D\u0430 .tcl, Def \u2014 \u043D\u0430 .def.");
                IniEntry extension = section.Find("Extension");
                if (extension != null) post.DefaultExtension = ReadExtension(extension, path);
                IniEntry profile = section.Find("WorkOffsetProfile"), retractZ = section.Find("WorkOffsetG53Z");
                try
                {
                    if (profile != null) post.WorkOffsetProfile = WorkOffsetRules.Normalize(profile.Value);
                    if (retractZ != null)
                    {
                        decimal value;
                        if (!Decimal.TryParse(retractZ.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
                            throw new ArgumentException("WorkOffsetG53Z: \u043C\u0430\u0448\u0438\u043D\u043D\u0430\u044F \u043A\u043E\u043E\u0440\u0434\u0438\u043D\u0430\u0442\u0430 Z, \u0434\u0435\u0441\u044F\u0442\u0438\u0447\u043D\u044B\u0439 \u0440\u0430\u0437\u0434\u0435\u043B\u0438\u0442\u0435\u043B\u044C \u2014 \u0442\u043E\u0447\u043A\u0430.");
                        post.WorkOffsetG53Z = value;
                    }
                    WorkOffsetRules.FromPost(post);
                }
                catch (ArgumentException ex) { throw IniReader.Error(path, retractZ != null ? retractZ.Line : profile != null ? profile.Line : section.Line, ex.Message); }
                foreach (PostDefinition existing in config.Posts)
                    if (existing.Key == post.Key) throw IniReader.Error(path, section.Line, "\u042D\u0442\u0430 \u043F\u0430\u0440\u0430 TCL/DEF \u0443\u0436\u0435 \u0437\u0430\u0434\u0430\u043D\u0430 \u0432 INI.");
                config.Posts.Add(post);
            }
            else throw IniReader.Error(path, section.Line, "\u041D\u0435\u0438\u0437\u0432\u0435\u0441\u0442\u043D\u0430\u044F \u0441\u0435\u043A\u0446\u0438\u044F [" + section.Name + "].");
        }
        // A machine list is optional: the manual folder picker is always available.
        return config;
    }

    private static void Allowed(IniSection section, string path, string[] names)
    {
        foreach (IniEntry entry in section.Entries)
        {
            bool known = false;
            foreach (string name in names)
                if (String.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase)) known = true;
            if (!known) throw IniReader.Error(path, entry.Line, "\u041D\u0435\u0438\u0437\u0432\u0435\u0441\u0442\u043D\u044B\u0439 \u043F\u0430\u0440\u0430\u043C\u0435\u0442\u0440 " + entry.Key + " \u0432 [" + section.Name + "].");
        }
    }

    private static string ReadExtension(IniEntry entry, string path)
    {
        try { return PostFiles.Extension(entry.Value); }
        catch (ArgumentException ex) { throw IniReader.Error(path, entry.Line, ex.Message); }
    }

    private static string Resolve(IniEntry entry, string directory, Func<string, string> environment, string iniPath)
    {
        try { return ResolvePath(entry.Value, directory, environment); }
        catch (Exception ex) { throw IniReader.Error(iniPath, entry.Line, entry.Key + ": " + ex.Message); }
    }

    public static string ResolvePath(string value, string directory, Func<string, string> environment)
    {
        if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("\u041F\u0443\u0442\u044C \u043D\u0435 \u0434\u043E\u043B\u0436\u0435\u043D \u0431\u044B\u0442\u044C \u043F\u0443\u0441\u0442\u044B\u043C.");
        string expanded = PostCatalog.Expand(value, environment);
        if (Regex.IsMatch(expanded, @"\$\{|%[A-Za-z_][A-Za-z0-9_]*%|\$[A-Za-z_]"))
            throw new ArgumentException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0440\u0430\u0441\u043A\u0440\u044B\u0442\u044C \u043F\u0435\u0440\u0435\u043C\u0435\u043D\u043D\u0443\u044E \u0432 \u043F\u0443\u0442\u0438: " + value);
        // Windows drive-relative/root-relative paths depend on ambient process state.
        if (IOPath.DirectorySeparatorChar == '\\')
        {
            if (Regex.IsMatch(expanded, @"^[A-Za-z]:(?![\\/])") ||
                ((expanded.StartsWith("\\") || expanded.StartsWith("/")) &&
                 !expanded.StartsWith("\\\\") && !expanded.StartsWith("//")))
                throw new ArgumentException("\u0423\u043A\u0430\u0436\u0438\u0442\u0435 \u043F\u043E\u043B\u043D\u044B\u0439 \u043F\u0443\u0442\u044C \u0441 \u0434\u0438\u0441\u043A\u043E\u043C, UNC-\u043F\u0443\u0442\u044C \u0438\u043B\u0438 \u043E\u0442\u043D\u043E\u0441\u0438\u0442\u0435\u043B\u044C\u043D\u044B\u0439 \u043F\u0443\u0442\u044C \u0431\u0435\u0437 \u043D\u0430\u0447\u0430\u043B\u044C\u043D\u043E\u0433\u043E \u0441\u043B\u0435\u0448\u0430.");
            if (expanded.StartsWith(@"\\?\") || expanded.StartsWith(@"\\.\"))
                throw new ArgumentException("\u0421\u043B\u0443\u0436\u0435\u0431\u043D\u044B\u0435 \u043F\u0443\u0442\u0438 \u0443\u0441\u0442\u0440\u043E\u0439\u0441\u0442\u0432 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u044E\u0442\u0441\u044F.");
        }
        string result = IOPath.GetFullPath(IOPath.IsPathRooted(expanded) ? expanded : IOPath.Combine(directory, expanded));
        if (IOPath.DirectorySeparatorChar == '\\')
        {
            string root = IOPath.GetPathRoot(result);
            if (root.StartsWith("\\\\") && root.Trim('\\').Split('\\').Length < 2)
                throw new ArgumentException("\u0412 UNC-\u043F\u0443\u0442\u0438 \u043D\u0443\u0436\u043D\u044B \u0441\u0435\u0440\u0432\u0435\u0440 \u0438 \u043E\u0431\u0449\u0430\u044F \u043F\u0430\u043F\u043A\u0430.");
        }
        return result;
    }

    public List<PostDefinition> GetPosts(Func<string, string> environment)
    {
        List<PostDefinition> posts = new List<PostDefinition>();
        HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PostDefinition post in Posts) { posts.Add(post); keys.Add(post.Key); }
        string registry = PostList;
        if (registry == "auto")
        {
            registry = PostCatalog.FindRegistry(environment);
            if (registry.Length > 0 && !File.Exists(registry)) registry = "";
        }
        if (registry.Length > 0)
            foreach (PostDefinition post in PostCatalog.Read(registry, environment))
                if (keys.Add(post.Key)) posts.Add(post);
        return posts;
    }

    public List<MachineTarget> GetMachines()
    {
        List<MachineTarget> machines = new List<MachineTarget>();
        HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Explicit entries also let the user rename an automatically found machine.
        foreach (MachineTarget target in ExplicitMachines) AddMachine(machines, paths, names, target);
        foreach (MachineTarget root in MachineRoots)
        {
            List<string> numbers = PostFiles.Machines(root.DirectoryPath);
            foreach (string number in numbers)
            {
                string name = MachineRoots.Count > 1 ? root.Name + " \u2014 " + number : number;
                AddMachine(machines, paths, names, new MachineTarget(name, IOPath.Combine(root.DirectoryPath, number)));
            }
        }
        if (machines.Count == 0) throw new InvalidOperationException("\u0412 INI \u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D\u044B \u0434\u043E\u0441\u0442\u0443\u043F\u043D\u044B\u0435 \u0441\u0442\u0430\u043D\u043A\u0438:\u000A" + FilePath);
        return machines;
    }

    public List<MachineTarget> GetAvailableMachines(out List<string> warnings)
    {
        MachineScan scan = new MachineScan(this);
        scan.Wait();
        return scan.Results(null, out warnings);
    }

    private void AddMachine(List<MachineTarget> machines, HashSet<string> paths, HashSet<string> names, MachineTarget target)
    {
        if (!Directory.Exists(target.DirectoryPath))
            throw new DirectoryNotFoundException("\u041F\u0430\u043F\u043A\u0430 \u00AB" + target.Name + "\u00BB \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430:\u000A" + target.DirectoryPath + "\u000A\u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 INI: " + FilePath);
        string normalized = IOPath.GetFullPath(target.DirectoryPath).TrimEnd(new char[] { IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar });
        if (!paths.Add(normalized)) return;
        if (!names.Add(target.Name))
            throw new FormatException("\u041E\u0434\u0438\u043D\u0430\u043A\u043E\u0432\u0430\u044F \u043F\u043E\u0434\u043F\u0438\u0441\u044C \u043A\u043D\u043E\u043F\u043A\u0438 \u00AB" + target.Name + "\u00BB \u0443 \u0440\u0430\u0437\u043D\u044B\u0445 \u043F\u0430\u043F\u043E\u043A. \u0423\u043A\u0430\u0436\u0438\u0442\u0435 \u0440\u0430\u0437\u043D\u044B\u0435 \u0438\u043C\u0435\u043D\u0430 \u0432 INI:\u000A" + FilePath);
        machines.Add(target);
    }
}

// SHA256 lives in different assemblies in .NET Framework and .NET 10.
// Resolve the installed implementation at runtime without adding compiler refs.
public static class RuntimeHash
{
    public static string Compute(Stream input)
    {
        Type type = Type.GetType("System.Security.Cryptography.SHA256, System.Security.Cryptography", false);
        if (type == null) type = typeof(object).Assembly.GetType("System.Security.Cryptography.SHA256", false);
        if (type == null) type = Type.GetType("System.Security.Cryptography.SHA256, System.Security.Cryptography.Algorithms", false);
        if (type == null) throw new InvalidOperationException("\u0412 \u0441\u0440\u0435\u0434\u0435 NX \u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D \u0441\u0438\u0441\u0442\u0435\u043C\u043D\u044B\u0439 SHA256 \u0434\u043B\u044F \u043F\u0440\u043E\u0432\u0435\u0440\u043A\u0438 \u043A\u043E\u043F\u0438\u0440\u043E\u0432\u0430\u043D\u0438\u044F.");
        MethodInfo factory = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
            null, Type.EmptyTypes, null);
        if (factory == null) throw new MissingMethodException(type.FullName, "Create");
        object algorithm = factory.Invoke(null, null);
        using ((IDisposable)algorithm)
        {
            MethodInfo compute = algorithm.GetType().GetMethod("ComputeHash", new Type[] { typeof(Stream) });
            return Convert.ToBase64String((byte[])compute.Invoke(algorithm, new object[] { input }));
        }
    }
}

public sealed class FileSnapshot
{
    public bool Exists;
    public string Hash;
    public static FileSnapshot Read(string path)
    {
        if (Directory.Exists(path)) throw new IOException("\u0412\u043C\u0435\u0441\u0442\u043E \u0444\u0430\u0439\u043B\u0430 \u0441\u0443\u0449\u0435\u0441\u0442\u0432\u0443\u0435\u0442 \u043F\u0430\u043F\u043A\u0430: " + path);
        FileSnapshot state = new FileSnapshot();
        try
        {
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            { state.Hash = RuntimeHash.Compute(input); state.Exists = true; }
        }
        catch (FileNotFoundException) { state.Exists = false; }
        return state;
    }
    public bool Matches(FileSnapshot other)
    { return Exists == other.Exists && (!Exists || Hash == other.Hash); }
}

public sealed class OutputCopy
{
    public string Description;
    public string Destination;
    public FileSnapshot Approved;
    public bool Saved;
    public OutputCopy(string description, string destination)
    { Description = description; Destination = destination; }
}

public static class PostFiles
{
    public static string ProjectDirectory(string partPath)
    {
        if (String.IsNullOrWhiteSpace(partPath) || !IOPath.IsPathRooted(partPath) ||
            partPath.StartsWith("@DB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("\u0421\u043D\u0430\u0447\u0430\u043B\u0430 \u0441\u043E\u0445\u0440\u0430\u043D\u0438\u0442\u0435 \u0442\u0435\u043A\u0443\u0449\u0438\u0439 CAM-\u043F\u0440\u043E\u0435\u043A\u0442 \u0432 \u0444\u0430\u0439\u043B .prt.\u000A\u041A\u043E\u043F\u0438\u044F \u0423\u041F \u0431\u0443\u0434\u0435\u0442 \u0441\u043E\u0445\u0440\u0430\u043D\u044F\u0442\u044C\u0441\u044F \u0440\u044F\u0434\u043E\u043C \u0441 \u044D\u0442\u0438\u043C \u0444\u0430\u0439\u043B\u043E\u043C.");
        string full = IOPath.GetFullPath(partPath);
        if (!File.Exists(full))
            throw new FileNotFoundException("\u0424\u0430\u0439\u043B \u043F\u0440\u043E\u0435\u043A\u0442\u0430 \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u0435\u043D. \u0421\u043E\u0445\u0440\u0430\u043D\u0438\u0442\u0435 \u043F\u0440\u043E\u0435\u043A\u0442 \u0438\u043B\u0438 \u043F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0434\u043E\u0441\u0442\u0443\u043F \u043A \u043D\u0435\u043C\u0443:\u000A" + full);
        string directory = IOPath.GetDirectoryName(full);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("\u041F\u0430\u043F\u043A\u0430 \u043F\u0440\u043E\u0435\u043A\u0442\u0430 \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430:\u000A" + directory);
        return directory;
    }

    public static List<OutputCopy> CreateCopies(string partPath, string machineDirectory, string fileName)
    { return CreateCopies(partPath, machineDirectory, fileName, true); }

    public static List<OutputCopy> CreateCopies(string partPath, string machineDirectory, string fileName, bool saveToProject)
    {
        ValidateLeaf(fileName);
        string projectDirectory = saveToProject ? ProjectDirectory(partPath) : null;
        if (!Directory.Exists(machineDirectory))
            throw new DirectoryNotFoundException("\u041F\u0430\u043F\u043A\u0430 \u0432\u044B\u0432\u043E\u0434\u0430 \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430:\u000A" + machineDirectory);
        List<string> destinations = new List<string>(), labels = new List<string>();
        if (saveToProject) { destinations.Add(IOPath.GetFullPath(IOPath.Combine(projectDirectory, fileName))); labels.Add("\u0420\u044F\u0434\u043E\u043C \u0441 \u043F\u0440\u043E\u0435\u043A\u0442\u043E\u043C"); }
        destinations.Add(IOPath.GetFullPath(IOPath.Combine(machineDirectory, fileName))); labels.Add("\u0412 \u043F\u0430\u043F\u043A\u0435 \u0432\u044B\u0432\u043E\u0434\u0430");
        string fullPartPath = !String.IsNullOrWhiteSpace(partPath) && IOPath.IsPathRooted(partPath) && !partPath.StartsWith("@DB", StringComparison.OrdinalIgnoreCase) ? IOPath.GetFullPath(partPath) : "";
        List<OutputCopy> copies = new List<OutputCopy>();
        for (int i = 0; i < destinations.Count; i++)
        {
            string destination = destinations[i];
            if (String.Equals(destination, fullPartPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("\u0418\u043C\u044F \u0432\u044B\u0445\u043E\u0434\u043D\u043E\u0439 \u0423\u041F \u0441\u043E\u0432\u043F\u0430\u043B\u043E \u0441 \u0444\u0430\u0439\u043B\u043E\u043C \u043F\u0440\u043E\u0435\u043A\u0442\u0430:\u000A" + fullPartPath +
                    "\u000A\u0418\u0437\u043C\u0435\u043D\u0438\u0442\u0435 \u0440\u0430\u0441\u0448\u0438\u0440\u0435\u043D\u0438\u0435 \u0423\u041F \u0438\u043B\u0438 \u0438\u043C\u044F \u043F\u0430\u043F\u043A\u0438 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u044B. \u0424\u0430\u0439\u043B \u043F\u0440\u043E\u0435\u043A\u0442\u0430 \u043D\u0435 \u043F\u0435\u0440\u0435\u0437\u0430\u043F\u0438\u0441\u044B\u0432\u0430\u0435\u0442\u0441\u044F.");
            if (destination.Length >= 248)
                throw new InvalidOperationException("\u0421\u043B\u0438\u0448\u043A\u043E\u043C \u0434\u043B\u0438\u043D\u043D\u044B\u0439 \u043F\u0443\u0442\u044C \u0432\u044B\u0445\u043E\u0434\u043D\u043E\u0433\u043E \u0444\u0430\u0439\u043B\u0430:\u000A" + destination);
            bool found = false;
            foreach (OutputCopy copy in copies)
            {
                if (!String.Equals(copy.Destination, destination, StringComparison.OrdinalIgnoreCase)) continue;
                copy.Description = "\u041F\u0430\u043F\u043A\u0430 \u043F\u0440\u043E\u0435\u043A\u0442\u0430 \u0438 \u043F\u0430\u043F\u043A\u0430 \u0432\u044B\u0432\u043E\u0434\u0430 \u0441\u043E\u0432\u043F\u0430\u0434\u0430\u044E\u0442";
                found = true;
                break;
            }
            if (!found) copies.Add(new OutputCopy(labels[i], destination));
        }
        return copies;
    }

    public static void SnapshotCopies(List<OutputCopy> copies)
    {
        foreach (OutputCopy copy in copies) copy.Approved = FileSnapshot.Read(copy.Destination);
    }

    public static void PublishCopies(string source, List<OutputCopy> copies) { PublishCopies(source, copies, null); }
    internal static void PublishCopies(string source, List<OutputCopy> copies, ExternalDriveSelection media)
    {
        if (media != null) media.EnsurePresent();
        if (copies.Count == 0) throw new InvalidOperationException("\u041D\u0435 \u0437\u0430\u0434\u0430\u043D\u044B \u043F\u0430\u043F\u043A\u0438 \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u044F \u0423\u041F.");
        // Keep the source read-locked for the whole operation on Windows, so both
        // destinations receive the same bytes. Successful copies are kept if a later one fails.
        using (FileStream sourceLock = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (sourceLock.Length == 0) throw new IOException("\u0412\u044B\u0445\u043E\u0434\u043D\u043E\u0439 \u0444\u0430\u0439\u043B \u043F\u0443\u0441\u0442.");
            // Check all approvals before the first mutation, then Publish rechecks each target.
            foreach (OutputCopy copy in copies)
            {
                if (copy.Approved == null)
                    throw new InvalidOperationException("\u041D\u0435 \u043F\u0440\u043E\u0432\u0435\u0440\u0435\u043D\u043E \u0441\u0443\u0449\u0435\u0441\u0442\u0432\u043E\u0432\u0430\u043D\u0438\u0435 \u0432\u044B\u0445\u043E\u0434\u043D\u043E\u0433\u043E \u0444\u0430\u0439\u043B\u0430:\u000A" + copy.Destination);
                if (!copy.Approved.Matches(FileSnapshot.Read(copy.Destination)))
                    throw new IOException("\u0424\u0430\u0439\u043B \u0438\u0437\u043C\u0435\u043D\u0438\u043B\u0441\u044F \u043F\u043E\u0441\u043B\u0435 \u043F\u043E\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043D\u0438\u044F. \u041F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A:\u000A" + copy.Destination);
            }
            foreach (OutputCopy copy in copies)
            {
                Publish(source, copy.Destination, copy.Approved, media);
                copy.Saved = true;
            }
        }
    }

    public static string SavedCopiesDescription(List<OutputCopy> copies)
    {
        List<string> lines = new List<string>();
        foreach (OutputCopy copy in copies)
        {
            if (!copy.Saved) continue;
            string text = copy.Description + ":\n" + copy.Destination;
            lines.Add(text);
        }
        return String.Join("\n\n", lines.ToArray());
    }

    public static void ValidateLeaf(string name)
    {
        if (String.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
            name.EndsWith(".") || name.EndsWith(" ") || Regex.IsMatch(name, "[<>:\"/\\\\|?*\\x00-\\x1F]"))
            throw new ArgumentException("\u0418\u043C\u044F \u043F\u0430\u043F\u043A\u0438 \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u044B \u043D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u043E \u0434\u043B\u044F \u0444\u0430\u0439\u043B\u0430 Windows: \u00AB" + name + "\u00BB.\u000A\u0418\u0441\u043F\u0440\u0430\u0432\u044C\u0442\u0435 \u0438\u043C\u044F \u043F\u0430\u043F\u043A\u0438 \u0432 NX \u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A.");
        string stem = name.Split('.')[0].TrimEnd(' ');
        if (Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase))
            throw new ArgumentException("\u0418\u043C\u044F \u0437\u0430\u0440\u0435\u0437\u0435\u0440\u0432\u0438\u0440\u043E\u0432\u0430\u043D\u043E Windows: " + name);
    }
    public static string Extension(string input)
    {
        string extension = input.Trim();
        if (extension.Length == 0) return "";
        if (!extension.StartsWith(".")) extension = "." + extension;
        if (!Regex.IsMatch(extension, @"^\.[A-Za-z0-9_]{1,16}$"))
            throw new ArgumentException("\u0420\u0430\u0441\u0448\u0438\u0440\u0435\u043D\u0438\u0435 \u0434\u043E\u043B\u0436\u043D\u043E \u0438\u043C\u0435\u0442\u044C \u0432\u0438\u0434 .nc, .mpf, .h \u0438\u043B\u0438 \u0431\u044B\u0442\u044C \u043F\u0443\u0441\u0442\u044B\u043C.");
        return extension;
    }
    public static List<string> Machines(string root) { return Machines(root, null); }
    internal static List<string> Machines(string root, Func<bool> stopped)
    {
        List<string> machines = new List<string>();
        try
        {
            if (stopped != null && stopped()) return machines;
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                if (stopped != null && stopped()) return machines;
                string name = IOPath.GetFileName(folder);
                if (Regex.IsMatch(name, @"^[0-9]+$")) machines.Add(name);
            }
        }
        catch (Exception ex) { throw new IOException("\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u043F\u0440\u043E\u0447\u0438\u0442\u0430\u0442\u044C \u043F\u0430\u043F\u043A\u0438 \u0441\u0442\u0430\u043D\u043A\u043E\u0432:\u000A" + root + "\n\n" + ex.Message, ex); }
        machines.Sort(delegate(string a, string b)
        {
            string aa = a.TrimStart('0'), bb = b.TrimStart('0');
            int result = aa.Length.CompareTo(bb.Length);
            if (result == 0) result = String.CompareOrdinal(aa, bb);
            return result == 0 ? String.CompareOrdinal(a, b) : result;
        });
        if (machines.Count == 0) throw new IOException("\u0412 \u043F\u0430\u043F\u043A\u0435 \u043D\u0435\u0442 \u043F\u043E\u0434\u043F\u0430\u043F\u043E\u043A \u0441 \u043D\u043E\u043C\u0435\u0440\u0430\u043C\u0438 \u0441\u0442\u0430\u043D\u043A\u043E\u0432:\u000A" + root);
        return machines;
    }
    public static string MachineDirectory(string root, string machine)
    {
        if (!Regex.IsMatch(machine, @"^[0-9]+$")) throw new ArgumentException("\u041D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u044B\u0439 \u043D\u043E\u043C\u0435\u0440 \u0441\u0442\u0430\u043D\u043A\u0430.");
        string directory = IOPath.Combine(root, machine);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("\u041F\u0430\u043F\u043A\u0430 \u0441\u0442\u0430\u043D\u043A\u0430 \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430:\u000A" + directory);
        return directory;
    }
    public static string NewTemporaryDirectory()
    {
        string directory = IOPath.Combine(IOPath.GetTempPath(), "NXPOST_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    public static void DeleteTemporaryDirectory(string directory)
    {
        // Called only with the directory created for this run, never with a user folder.
        if (!String.IsNullOrEmpty(directory) && Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    private static bool IsWarningReport(string path, string primary)
    {
        string expected = IOPath.GetFileNameWithoutExtension(primary) + "_warning.out";
        return String.Equals(IOPath.GetFileName(path), expected, StringComparison.OrdinalIgnoreCase);
    }

    public static void ValidateOutput(string directory, string primary)
    {
        FileInfo file = new FileInfo(primary);
        if (!file.Exists || file.Length == 0)
            throw new IOException("NX \u043D\u0435 \u0441\u043E\u0437\u0434\u0430\u043B \u043D\u0435\u043F\u0443\u0441\u0442\u043E\u0439 \u0444\u0430\u0439\u043B \u0441 \u043E\u0436\u0438\u0434\u0430\u0435\u043C\u044B\u043C \u0438\u043C\u0435\u043D\u0435\u043C:\u000A" + primary +
                "\u000A\u041F\u0440\u043E\u0432\u0435\u0440\u044C\u0442\u0435 \u0441\u043E\u043E\u0431\u0449\u0435\u043D\u0438\u044F NX \u0438 \u043D\u0430\u0441\u0442\u0440\u043E\u0439\u043A\u0438 \u0438\u043C\u0435\u043D\u0438 \u0444\u0430\u0439\u043B\u0430 \u0432 \u043F\u043E\u0441\u0442\u043F\u0440\u043E\u0446\u0435\u0441\u0441\u043E\u0440\u0435. \u041F\u0435\u0440\u0435\u043D\u043E\u0441 \u043D\u0430 \u0441\u0442\u0430\u043D\u043E\u043A \u043D\u0435 \u0432\u044B\u043F\u043E\u043B\u043D\u0435\u043D.");
        if (Directory.GetDirectories(directory).Length > 0)
            throw new IOException("\u041F\u043E\u0441\u0442 \u0441\u043E\u0437\u0434\u0430\u043B \u0432\u043B\u043E\u0436\u0435\u043D\u043D\u044B\u0435 \u043F\u0430\u043F\u043A\u0438. \u0410\u0432\u0442\u043E\u043C\u0430\u0442\u0438\u0447\u0435\u0441\u043A\u0438\u0439 \u043F\u0435\u0440\u0435\u043D\u043E\u0441 \u043C\u043D\u043E\u0433\u043E\u043A\u043E\u043C\u043F\u043E\u043D\u0435\u043D\u0442\u043D\u043E\u0433\u043E \u0440\u0435\u0437\u0443\u043B\u044C\u0442\u0430\u0442\u0430 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F.");
        List<string> extra = new List<string>();
        foreach (string path in Directory.GetFiles(directory))
        {
            if (String.Equals(IOPath.GetFullPath(path), IOPath.GetFullPath(primary), StringComparison.OrdinalIgnoreCase)) continue;
            if (IsWarningReport(path, primary)) continue;
            string extension = IOPath.GetExtension(path).ToLowerInvariant();
            if (extension == ".lpt" || extension == ".log") continue;
            extra.Add(IOPath.GetFileName(path));
        }
        if (extra.Count > 0)
            throw new IOException("\u041F\u043E\u0441\u0442 \u0441\u043E\u0437\u0434\u0430\u043B \u0434\u043E\u043F\u043E\u043B\u043D\u0438\u0442\u0435\u043B\u044C\u043D\u044B\u0435 \u0444\u0430\u0439\u043B\u044B:\u000A" + String.Join("\n", extra.ToArray()) +
                "\u000A\u000A\u0414\u043B\u044F \u043E\u0434\u043D\u043E\u0439 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u043E\u0439 \u043F\u0430\u043F\u043A\u0438 \u043F\u043E\u0441\u0442 \u0434\u043E\u043B\u0436\u0435\u043D \u0441\u043E\u0437\u0434\u0430\u0432\u0430\u0442\u044C \u043E\u0434\u0438\u043D \u0444\u0430\u0439\u043B \u0423\u041F. \u041F\u0430\u043A\u0435\u0442 \u043D\u0435 \u043F\u0435\u0440\u0435\u043D\u0435\u0441\u0451\u043D; \u0432\u0440\u0435\u043C\u0435\u043D\u043D\u044B\u0435 \u0444\u0430\u0439\u043B\u044B \u0443\u0434\u0430\u043B\u044F\u044E\u0442\u0441\u044F.");
    }

    public static string Publish(string source, string destination, FileSnapshot approved) { return Publish(source, destination, approved, null); }
    private static string Publish(string source, string destination, FileSnapshot approved, ExternalDriveSelection media)
    {
        if (media != null) media.EnsurePresent();
        string directory = IOPath.GetDirectoryName(destination);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("\u041F\u0430\u043F\u043A\u0430 \u0441\u043E\u0445\u0440\u0430\u043D\u0435\u043D\u0438\u044F \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430:\u000A" + directory);
        string temp = IOPath.Combine(directory, ".NXPOST_" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            // CreateNew and exclusive access never expose a partially copied NC file.
            using (FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (FileStream output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (input.Length == 0) throw new IOException("\u0412\u044B\u0445\u043E\u0434\u043D\u043E\u0439 \u0444\u0430\u0439\u043B \u043F\u0443\u0441\u0442.");
                input.CopyTo(output);
                output.Flush(true);
            }
            if (media != null) media.EnsurePresent();
            if (!FileSnapshot.Read(source).Matches(FileSnapshot.Read(temp)))
                throw new IOException("\u041A\u043E\u043F\u0438\u044F \u0444\u0430\u0439\u043B\u0430 \u043D\u0435 \u043F\u0440\u043E\u0448\u043B\u0430 \u043F\u0440\u043E\u0432\u0435\u0440\u043A\u0443. \u0417\u0430\u043C\u0435\u043D\u0430 \u043D\u0435 \u0432\u044B\u043F\u043E\u043B\u043D\u0435\u043D\u0430.");
            if (!approved.Matches(FileSnapshot.Read(destination)))
                throw new IOException("\u0424\u0430\u0439\u043B \u0438\u0437\u043C\u0435\u043D\u0438\u043B\u0441\u044F \u043F\u043E\u0441\u043B\u0435 \u0432\u044B\u0431\u043E\u0440\u0430. \u041F\u043E\u0432\u0442\u043E\u0440\u0438\u0442\u0435 \u0437\u0430\u043F\u0443\u0441\u043A, \u0447\u0442\u043E\u0431\u044B \u043D\u0435 \u0437\u0430\u0442\u0435\u0440\u0435\u0442\u044C \u0447\u0443\u0436\u0443\u044E \u0432\u0435\u0440\u0441\u0438\u044E:\u000A" + destination);
            if (approved.Exists)
            {
                // No delete+copy fallback: if the share cannot replace, keep the original.
                File.Replace(temp, destination, null);
            }
            else File.Move(temp, destination); // No overwrite if a competing file appears.
            return "";
        }
        catch (Exception ex)
        {
            string note = "\u041D\u0435 \u0443\u0434\u0430\u043B\u043E\u0441\u044C \u0441\u043E\u0445\u0440\u0430\u043D\u0438\u0442\u044C \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C\u0443:\u000A" + destination + "\n\n" + ex.Message;
            throw new IOException(note, ex);
        }
        finally { if (File.Exists(temp)) { try { File.Delete(temp); } catch { } } }
    }
}

public static class ProgramNames
{
    public static string DefaultNumber(string folder)
    {
        try { return Normalize(folder); } catch (ArgumentException) { return ""; }
    }
    public static string Normalize(string value)
    {
        Match match = Regex.Match((value ?? "").Trim(), @"^[Oo]?([0-9]{1,8})$");
        if (!match.Success || UInt32.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) == 0)
            throw new ArgumentException("\u0412\u0432\u0435\u0434\u0438\u0442\u0435 \u043D\u043E\u043C\u0435\u0440 \u0423\u041F \u043E\u0442 1 \u0434\u043E 99999999, \u043D\u0430\u043F\u0440\u0438\u043C\u0435\u0440 O1659 \u0438\u043B\u0438 1659.");
        return "O" + match.Groups[1].Value;
    }
    public static string[] Resolve(string[] folders, string[] entered, string suffix)
    {
        if (entered != null && entered.Length != folders.Length) throw new ArgumentException("\u041A\u043E\u043B\u0438\u0447\u0435\u0441\u0442\u0432\u043E \u043D\u043E\u043C\u0435\u0440\u043E\u0432 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043A\u043E\u043B\u0438\u0447\u0435\u0441\u0442\u0432\u0443 \u0423\u041F.");
        string[] result = new string[folders.Length];
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<uint> numbers = new HashSet<uint>();
        for (int i = 0; i < folders.Length; i++)
        {
            string name = entered == null ? folders[i] : Normalize(entered[i]);
            PostFiles.ValidateLeaf(name); PostFiles.ValidateLeaf(name + suffix);
            if (!names.Add(name)) throw new ArgumentException("\u041F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F \u0438\u043C\u044F \u0423\u041F \u00AB" + name + "\u00BB. \u0412\u043A\u043B\u044E\u0447\u0438\u0442\u0435 \u00AB\u041D\u0430\u0437\u043D\u0430\u0447\u0438\u0442\u044C \u0438\u043C\u044F \u0423\u041F\u00BB \u0438 \u0443\u043A\u0430\u0436\u0438\u0442\u0435 \u0440\u0430\u0437\u043D\u044B\u0435 \u043D\u043E\u043C\u0435\u0440\u0430.");
            if (entered != null && !numbers.Add(UInt32.Parse(name.Substring(1), CultureInfo.InvariantCulture)))
                throw new ArgumentException("\u041D\u043E\u043C\u0435\u0440 \u00AB" + name + "\u00BB \u043F\u043E\u0432\u0442\u043E\u0440\u044F\u0435\u0442\u0441\u044F. \u0412\u0435\u0434\u0443\u0449\u0438\u0435 \u043D\u0443\u043B\u0438 \u043D\u0435 \u0434\u0435\u043B\u0430\u044E\u0442 \u043D\u043E\u043C\u0435\u0440 \u0434\u0440\u0443\u0433\u0438\u043C.");
            result[i] = name;
        }
        return result;
    }

    public static void AssignNumber(string path, string name)
    {
        if (new FileInfo(path).Length > 512L * 1024 * 1024) throw new IOException("\u0423\u041F \u043F\u0440\u0435\u0432\u044B\u0448\u0430\u0435\u0442 512 \u041C\u0411. \u041D\u0430\u0437\u043D\u0430\u0447\u0435\u043D\u0438\u0435 \u043D\u043E\u043C\u0435\u0440\u0430 \u043E\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D\u043E.");
        byte[] changed = RewriteNumber(File.ReadAllBytes(path), name);
        File.WriteAllBytes(path, changed); // Staging only; the original destinations are untouched.
    }

    public static byte[] RewriteNumber(byte[] raw, string name)
    {
        name = Normalize(name);
        int offset = raw.Length >= 3 && raw[0] == 0xef && raw[1] == 0xbb && raw[2] == 0xbf ? 3 : 0;
        if (raw.Length >= 2 && ((raw[0] == 0xff && raw[1] == 0xfe) || (raw[0] == 0xfe && raw[1] == 0xff)))
            throw new IOException("\u041D\u0430\u0437\u043D\u0430\u0447\u0435\u043D\u0438\u0435 \u043D\u043E\u043C\u0435\u0440\u0430 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442 ASCII/UTF-8/\u043E\u0434\u043D\u043E\u0431\u0430\u0439\u0442\u043E\u0432\u0443\u044E \u0423\u041F, \u043D\u043E \u043D\u0435 UTF-16.");
        // ASCII decoding preserves offsets: every input byte maps to one char.
        // Only header digits are replaced in the original byte array; all other
        // bytes, comments, encodings, line endings and motions stay unchanged.
        string text = Encoding.ASCII.GetString(raw, offset, raw.Length - offset);
        Match header = Regex.Match(text, @"\A[ \t\r\n]*(?:%[ \t]*(?:\r\n|\r|\n)[ \t\r\n]*)?O([0-9]{1,8})(?=[ \t\r\n(]|$)");
        if (!header.Success) throw new IOException("\u041D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D \u043E\u0434\u043D\u043E\u0437\u043D\u0430\u0447\u043D\u044B\u0439 O-\u043D\u043E\u043C\u0435\u0440 \u0432 \u043D\u0430\u0447\u0430\u043B\u0435 \u0423\u041F. \u041D\u0430\u0437\u043D\u0430\u0447\u0435\u043D\u0438\u0435 \u0438\u043C\u0435\u043D\u0438 \u0440\u0430\u0431\u043E\u0442\u0430\u0435\u0442 \u0441 FANUC-\u0444\u043E\u0440\u043C\u0430\u0442\u043E\u043C O1\u2026O99999999; \u0444\u0430\u0439\u043B \u043D\u0435 \u0438\u0437\u043C\u0435\u043D\u0451\u043D.");
        StringBuilder outside = new StringBuilder(); bool comment = false;
        for (int i = header.Length; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(')
            {
                if (comment) throw new IOException("\u0412\u043B\u043E\u0436\u0435\u043D\u043D\u044B\u0435 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0438: \u043D\u0435\u043B\u044C\u0437\u044F \u0431\u0435\u0437\u043E\u043F\u0430\u0441\u043D\u043E \u043F\u0440\u043E\u0432\u0435\u0440\u0438\u0442\u044C \u0435\u0434\u0438\u043D\u0441\u0442\u0432\u0435\u043D\u043D\u044B\u0439 \u043D\u043E\u043C\u0435\u0440 \u0423\u041F.");
                comment = true; outside.Append(' ');
            }
            else if (c == ')')
            {
                if (!comment) throw new IOException("\u041B\u0438\u0448\u043D\u044F\u044F \u0437\u0430\u043A\u0440\u044B\u0432\u0430\u044E\u0449\u0430\u044F \u0441\u043A\u043E\u0431\u043A\u0430 \u0432 \u0423\u041F.");
                comment = false; outside.Append(' ');
            }
            else if (c == '\r' || c == '\n') outside.Append('\n');
            else outside.Append(comment ? ' ' : c);
        }
        if (comment || Regex.IsMatch(outside.ToString(), @"(?m)^[ \t]*(?:O[ \t]*[0-9]|:[ \t]*[0-9]|<)", RegexOptions.IgnoreCase))
            throw new IOException("\u0412 \u0423\u041F \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C \u0438\u043B\u0438 \u043D\u0435\u0437\u0430\u043A\u0440\u044B\u0442\u044B\u0439 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0439. \u041D\u043E\u043C\u0435\u0440 \u043D\u0435 \u043D\u0430\u0437\u043D\u0430\u0447\u0435\u043D.");
        System.Text.RegularExpressions.Group digits = header.Groups[1]; int start = offset + digits.Index;
        byte[] replacement = Encoding.ASCII.GetBytes(name.Substring(1));
        byte[] output = new byte[raw.Length - digits.Length + replacement.Length];
        Buffer.BlockCopy(raw, 0, output, 0, start);
        Buffer.BlockCopy(replacement, 0, output, start, replacement.Length);
        Buffer.BlockCopy(raw, start + digits.Length, output, start + replacement.Length, raw.Length - start - digits.Length);
        return output;
    }
}

public sealed class RouterPreferences
{
    public string FilePath;
    public bool SaveToProject = true;
    public string LastFolder = "";
    internal Dictionary<string,string> MachineCache = new Dictionary<string,string>(StringComparer.Ordinal);
    internal void RememberMachines(Dictionary<string,string> snapshot)
    {
        bool same = MachineCache.Count == snapshot.Count;
        foreach (KeyValuePair<string,string> entry in snapshot)
        {
            string prior;
            if (!MachineCache.TryGetValue(entry.Key, out prior) || prior != entry.Value) { same = false; break; }
        }
        if (same) return;
        Dictionary<string,string> old = MachineCache;
        MachineCache = snapshot;
        try { SaveState(SaveToProject, LastFolder); }
        catch { MachineCache = old; throw; }
    }
    private string CacheText()
    {
        if (MachineCache.Count == 0) return "";
        StringBuilder text = new StringBuilder("\r\n[MachineCache]\r\n");
        foreach (KeyValuePair<string,string> row in MachineCache)
            text.Append(row.Key).Append('=').Append(row.Value).Append("\r\n");
        return text.ToString();
    }
    public static string DefaultPath()
    {
        return IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NX_Postprocess_To_Machine", "LastChoice.ini");
    }
    public static RouterPreferences Load(string path)
    {
        RouterPreferences value = new RouterPreferences(); value.FilePath = IOPath.GetFullPath(path);
        if (!File.Exists(value.FilePath)) return value;
        foreach (IniSection section in IniReader.Read(value.FilePath))
            if (String.Equals(section.Name, "LastChoice", StringComparison.OrdinalIgnoreCase))
            {
                IniEntry entry = section.Find("SaveToProject");
                if (entry != null)
                {
                    if (entry.Value != "0" && entry.Value != "1") throw IniReader.Error(path, entry.Line, "SaveToProject: 0 \u0438\u043B\u0438 1.");
                    value.SaveToProject = entry.Value == "1";
                }
                entry = section.Find("LastFolder");
                if (entry != null) value.LastFolder = entry.Value;
            }
            else if (String.Equals(section.Name, "MachineCache", StringComparison.OrdinalIgnoreCase))
                foreach (IniEntry row in section.Entries)
                    value.MachineCache[row.Key] = row.Value;
        return value;
    }
    public void Save(bool enabled)
    { SaveState(enabled, LastFolder); }

    public void SaveLastFolder(string folder)
    {
        if (String.IsNullOrWhiteSpace(folder) || !IOPath.IsPathRooted(folder))
            throw new ArgumentException("\u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u043F\u043E\u043B\u043D\u044B\u0439 \u043F\u0443\u0442\u044C \u043A \u043F\u0430\u043F\u043A\u0435 \u0432\u044B\u0432\u043E\u0434\u0430.");
        string full = IOPath.GetFullPath(folder);
        if (full.IndexOfAny(new char[] { '\r', '\n', '\0', '"' }) >= 0)
            throw new ArgumentException("\u041F\u0443\u0442\u044C \u0441\u043E\u0434\u0435\u0440\u0436\u0438\u0442 \u043D\u0435\u0434\u043E\u043F\u0443\u0441\u0442\u0438\u043C\u044B\u0435 \u0441\u0438\u043C\u0432\u043E\u043B\u044B.");
        if (!MachineScan.Accessible(full)) throw new DirectoryNotFoundException("\u041F\u0430\u043F\u043A\u0430 \u0432\u044B\u0432\u043E\u0434\u0430 \u043D\u0435\u0434\u043E\u0441\u0442\u0443\u043F\u043D\u0430:\u000A" + full);
        SaveState(SaveToProject, full);
    }

    private void SaveState(bool enabled, string lastFolder)
    {
        string directory = IOPath.GetDirectoryName(FilePath); Directory.CreateDirectory(directory);
        string temp = IOPath.Combine(directory, ".LASTCHOICE_" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes("; NX_Postprocess_To_Machine " + ScriptInfo.SCRIPT_VERSION + "\r\n[LastChoice]\r\nSaveToProject=" + (enabled ? "1" : "0") + "\r\nLastFolder=\"" + lastFolder + "\"\r\n" + CacheText());
            using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null); else File.Move(temp, FilePath);
            SaveToProject = enabled;
            LastFolder = lastFolder;
        }
        finally { if (File.Exists(temp)) { try { File.Delete(temp); } catch { } } }
    }
}

public sealed class PreparedOutput
{
    public readonly string Source;
    public readonly List<OutputCopy> Copies;
    public PreparedOutput(string source, List<OutputCopy> copies) { Source = source; Copies = copies; }
}

// FANUC Memory Card Program Tool v4 container, big endian, flat O-number entries.
// Fresh compact images are built in staging. No in-place writes to a live BIN.
// Layout and numeric-entry accounting checked against the supplied v4 executable.
public enum FanucBinMode { Off, Merge, New }

public sealed class FanucProgram
{
    public uint Number;
    public uint Stamp;
    public byte[] Body;
    public string Name { get { return "O" + Number.ToString(CultureInfo.InvariantCulture); } }
}

public sealed class FanucImage
{
    public int CapacityBlocks;
    public uint Serial;
    public readonly List<FanucProgram> Programs = new List<FanucProgram>();
}

public static class FanucBin
{
    public const string FileName = "FANUCPRG.BIN";
    public const int DataOffset = 0x3ee00;
    public const int MaxPrograms = 63;
    private const long MaxText = 512L * 1024 * 1024;

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidDataException("FANUCPRG.BIN: " + message); }
    private static uint U32(byte[] b, int o)
    { return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]; }
    private static int U16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
    private static void Put32(byte[] b, int o, uint v)
    { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
    private static void Put16(byte[] b, int o, int v)
    { b[o] = (byte)(v >> 8); b[o + 1] = (byte)v; }
    private static byte[] ReadAt(FileStream f, long offset, int count)
    {
        Require(offset >= 0 && offset <= f.Length - count, "\u043E\u0431\u0440\u0430\u0449\u0435\u043D\u0438\u0435 \u0437\u0430 \u043F\u0440\u0435\u0434\u0435\u043B\u044B \u0444\u0430\u0439\u043B\u0430.");
        byte[] b = new byte[count]; f.Position = offset;
        int n = 0;
        while (n < count)
        { int got = f.Read(b, n, count - n); if (got == 0) throw new EndOfStreamException(); n += got; }
        return b;
    }
    private static byte Checksum(byte[] block, int index)
    {
        uint v = (uint)index;
        byte sum = (byte)(v ^ (v >> 8) ^ (v >> 16) ^ (v >> 24));
        foreach (byte b in block) sum ^= b;
        return sum;
    }
    private static int BlocksFor(int length)
    { return 1 + (int)((Math.Max(0L, (long)length - 466) + 499) / 500); }

    public static FanucImage Read(string path)
    {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Require(f.Length >= DataOffset + 512 && f.Length <= 2147483648L, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u044B\u0439 \u0440\u0430\u0437\u043C\u0435\u0440 \u043A\u043E\u043D\u0442\u0435\u0439\u043D\u0435\u0440\u0430.");
            byte[] h = ReadAt(f, 0, 512), mirror = ReadAt(f, 512, 512);
            Require(U32(h, 0) == 0x336699cc && U32(mirror, 0) == U32(h, 0) && U32(mirror, 4) == U32(h, 4), "\u043D\u0435\u0432\u0435\u0440\u043D\u0430\u044F \u0441\u0438\u0433\u043D\u0430\u0442\u0443\u0440\u0430 \u0438\u043B\u0438 \u0438\u0434\u0435\u043D\u0442\u0438\u0444\u0438\u043A\u0430\u0442\u043E\u0440.");
            Require(U32(h, 8) == 65, "\u043E\u0431\u043D\u043E\u0432\u043B\u0435\u043D\u0438\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442 \u043A\u043E\u043D\u0442\u0435\u0439\u043D\u0435\u0440\u044B \u043D\u0430 63 \u0437\u0430\u043F\u0438\u0441\u0438; \u0432\u044B\u0431\u0440\u0430\u043D \u0434\u0440\u0443\u0433\u043E\u0439 \u0444\u043E\u0440\u043C\u0430\u0442.");
            int capacity = checked((int)U32(h, 12));
            Require(capacity > 0 && DataOffset + 512L * capacity == f.Length, "\u0440\u0430\u0437\u043C\u0435\u0440 \u0444\u0430\u0439\u043B\u0430 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u0437\u0430\u0433\u043E\u043B\u043E\u0432\u043A\u0443.");
            uint highBlock = U32(h, 16), highEntry = U32(h, 28);
            Require(highBlock <= capacity && highEntry >= 2 && highEntry <= 65, "\u043F\u043E\u0432\u0440\u0435\u0436\u0434\u0435\u043D\u044B \u0433\u0440\u0430\u043D\u0438\u0446\u044B \u043A\u0430\u0442\u0430\u043B\u043E\u0433\u0430.");
            Require(U32(h, 24) <= highBlock && U32(h, 36) >= 2 && U32(h, 36) <= 65, "\u043F\u043E\u0432\u0440\u0435\u0436\u0434\u0435\u043D\u044B \u0441\u0447\u0451\u0442\u0447\u0438\u043A\u0438.");
            // These bytes belong to a pending transaction journal. Never discard one.
            for (int i = 8; i < mirror.Length; i++) Require(mirror[i] == 0, "\u0435\u0441\u0442\u044C \u043D\u0435\u0437\u0430\u0432\u0435\u0440\u0448\u0451\u043D\u043D\u0430\u044F \u0442\u0440\u0430\u043D\u0437\u0430\u043A\u0446\u0438\u044F; \u043E\u0442\u043A\u0440\u043E\u0439\u0442\u0435 \u0438 \u0441\u043E\u0445\u0440\u0430\u043D\u0438\u0442\u0435 \u0444\u0430\u0439\u043B \u0448\u0442\u0430\u0442\u043D\u043E\u0439 \u0443\u0442\u0438\u043B\u0438\u0442\u043E\u0439.");
            for (int i = 40; i < h.Length; i++) Require(h[i] == 0, "\u043D\u0435\u0438\u0437\u0432\u0435\u0441\u0442\u043D\u043E\u0435 \u0440\u0430\u0441\u0448\u0438\u0440\u0435\u043D\u0438\u0435 \u0437\u0430\u0433\u043E\u043B\u043E\u0432\u043A\u0430.");
            byte[] catalog = ReadAt(f, 0x400, 65 * 64);
            Require(U32(catalog, 64) == 0xa0000000, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u0430\u044F \u043A\u043E\u0440\u043D\u0435\u0432\u0430\u044F \u043F\u0430\u043F\u043A\u0430.");
            FanucImage image = new FanucImage(); image.CapacityBlocks = capacity; image.Serial = U32(h, 4);
            HashSet<int> entries = new HashSet<int>(), blocks = new HashSet<int>();
            HashSet<uint> numbers = new HashSet<uint>();
            uint nextEntry = U32(catalog, 64 + 12), previousEntry = 1;
            long totalText = 0;
            while (nextEntry != 0)
            {
                Require(nextEntry >= 2 && nextEntry < highEntry && entries.Add((int)nextEntry), "\u0446\u0438\u043A\u043B \u0438\u043B\u0438 \u043D\u0435\u0432\u0435\u0440\u043D\u0430\u044F \u0441\u0441\u044B\u043B\u043A\u0430 \u0432 \u043A\u0430\u0442\u0430\u043B\u043E\u0433\u0435.");
                int o = (int)nextEntry * 64;
                Require(U32(catalog, o) == 0xe0000000, "\u043E\u0431\u043D\u043E\u0432\u043B\u0435\u043D\u0438\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442 \u0442\u043E\u043B\u044C\u043A\u043E \u0423\u041F \u0441 \u043D\u043E\u043C\u0435\u0440\u0430\u043C\u0438 O \u0432 \u043A\u043E\u0440\u043D\u0435, \u0431\u0435\u0437 \u0432\u043B\u043E\u0436\u0435\u043D\u043D\u044B\u0445 \u043F\u0430\u043F\u043E\u043A \u0438 \u0441\u043F\u0435\u0446\u0438\u0430\u043B\u044C\u043D\u044B\u0445 \u0430\u0442\u0440\u0438\u0431\u0443\u0442\u043E\u0432.");
                Require(U32(catalog, o + 4) == 0 && U32(catalog, o + 8) == previousEntry && U32(catalog, o + 20) == 0, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u044B\u0435 \u0430\u0442\u0440\u0438\u0431\u0443\u0442\u044B \u0438\u043B\u0438 \u043F\u043E\u0432\u0440\u0435\u0436\u0434\u0451\u043D\u043D\u044B\u0435 \u0441\u0432\u044F\u0437\u0438 \u0437\u0430\u043F\u0438\u0441\u0438.");
                uint number = U32(catalog, o + 28);
                Require(number > 0 && number <= 99999999 && numbers.Add(number), "\u043D\u0435\u0432\u0435\u0440\u043D\u044B\u0439 \u0438\u043B\u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u044F\u044E\u0449\u0438\u0439\u0441\u044F \u043D\u043E\u043C\u0435\u0440 \u0423\u041F.");
                int nameLength = 0;
                while (nameLength < 32 && catalog[o + 32 + nameLength] != 0) nameLength++;
                string name = Encoding.ASCII.GetString(catalog, o + 32, nameLength);
                Require(name == "O" + number.ToString(CultureInfo.InvariantCulture), "\u0438\u043C\u044F \u0437\u0430\u043F\u0438\u0441\u0438 \u043D\u0435 \u0441\u043E\u043E\u0442\u0432\u0435\u0442\u0441\u0442\u0432\u0443\u0435\u0442 \u043D\u043E\u043C\u0435\u0440\u0443 \u0423\u041F.");
                uint first = U32(catalog, o + 16);
                Require(first < highBlock, "\u043D\u0430\u0447\u0430\u043B\u044C\u043D\u044B\u0439 \u0431\u043B\u043E\u043A \u0437\u0430 \u0433\u0440\u0430\u043D\u0438\u0446\u0430\u043C\u0438 \u0434\u0430\u043D\u043D\u044B\u0445.");
                int current = (int)first, previous = -1, count = 0, declaredCount = 0, last = 0;
                long tail = -1;
                using (MemoryStream body = new MemoryStream())
                {
                    while (true)
                    {
                        Require(current >= 0 && current < highBlock && blocks.Add(current), "\u0446\u0438\u043A\u043B, \u043E\u0431\u0449\u0438\u0435 \u0431\u043B\u043E\u043A\u0438 \u0438\u043B\u0438 \u0432\u044B\u0445\u043E\u0434 \u0437\u0430 \u0433\u0440\u0430\u043D\u0438\u0446\u044B \u0423\u041F.");
                        byte[] block = ReadAt(f, DataOffset + 512L * current, 512);
                        Require(Checksum(block, current) == 0, "\u043A\u043E\u043D\u0442\u0440\u043E\u043B\u044C\u043D\u0430\u044F \u0441\u0443\u043C\u043C\u0430 \u0431\u043B\u043E\u043A\u0430 " + current + " \u043D\u0435 \u0441\u043E\u0432\u043F\u0430\u043B\u0430.");
                        Require(block[11] == 0 && U32(block, 0) == (previous < 0 ? 0U : unchecked((uint)(previous - current))), "\u043F\u043E\u0432\u0440\u0435\u0436\u0434\u0451\u043D \u043E\u0431\u0440\u0430\u0442\u043D\u044B\u0439 \u0443\u043A\u0430\u0437\u0430\u0442\u0435\u043B\u044C \u0431\u043B\u043E\u043A\u0430.");
                        int n = U16(block, 8), start = 12;
                        if (count == 0)
                        {
                            tail = (long)current + unchecked((int)U32(block, 12));
                            declaredCount = checked((int)U32(block, 16));
                            Require(declaredCount > 0 && declaredCount <= highBlock, "\u043D\u0435\u0432\u0435\u0440\u043D\u043E\u0435 \u0447\u0438\u0441\u043B\u043E \u0431\u043B\u043E\u043A\u043E\u0432 \u0423\u041F.");
                            // The length of the first numeric-program block includes a virtual
                            // nine-byte O header, which is stored in the catalog, not in text.
                            n -= 9; start = 28;
                            Require(n >= 0 && n <= 484, "\u043D\u0435\u0432\u0435\u0440\u043D\u0430\u044F \u0434\u043B\u0438\u043D\u0430 \u043F\u0435\u0440\u0432\u043E\u0433\u043E \u0431\u043B\u043E\u043A\u0430.");
                        }
                        else Require(n >= 0 && n <= 500, "\u043D\u0435\u0432\u0435\u0440\u043D\u0430\u044F \u0434\u043B\u0438\u043D\u0430 \u0431\u043B\u043E\u043A\u0430.");
                        totalText += n; Require(totalText <= MaxText, "\u0441\u0443\u043C\u043C\u0430\u0440\u043D\u044B\u0439 \u0442\u0435\u043A\u0441\u0442 \u0423\u041F \u043F\u0440\u0435\u0432\u044B\u0448\u0430\u0435\u0442 512 \u041C\u0411.");
                        body.Write(block, start, n); count++; last = current;
                        int delta = unchecked((int)U32(block, 4));
                        if (delta == 0) break;
                        Require(count < declaredCount, "\u0446\u0435\u043F\u043E\u0447\u043A\u0430 \u0434\u043B\u0438\u043D\u043D\u0435\u0435 \u0443\u043A\u0430\u0437\u0430\u043D\u043D\u043E\u0433\u043E \u0447\u0438\u0441\u043B\u0430 \u0431\u043B\u043E\u043A\u043E\u0432.");
                        previous = current;
                        long following = (long)current + delta;
                        Require(following >= 0 && following < highBlock, "\u043D\u0435\u0432\u0435\u0440\u043D\u044B\u0439 \u0441\u043B\u0435\u0434\u0443\u044E\u0449\u0438\u0439 \u0431\u043B\u043E\u043A.");
                        current = (int)following;
                    }
                    Require(count == declaredCount && tail == last, "\u043D\u0435 \u0441\u043E\u0432\u043F\u0430\u043B\u0438 \u0434\u043B\u0438\u043D\u0430 \u0446\u0435\u043F\u043E\u0447\u043A\u0438 \u0438\u043B\u0438 \u043F\u043E\u0441\u043B\u0435\u0434\u043D\u0438\u0439 \u0431\u043B\u043E\u043A.");
                    FanucProgram program = new FanucProgram(); program.Number = number;
                    program.Stamp = U32(catalog, o + 24); program.Body = body.ToArray();
                    image.Programs.Add(program);
                }
                previousEntry = nextEntry; nextEntry = U32(catalog, o + 12);
            }
            Require(image.Programs.Count + 2 == U32(h, 36) && blocks.Count == U32(h, 24), "\u0441\u0447\u0451\u0442\u0447\u0438\u043A\u0438 \u043D\u0435 \u0441\u043E\u0432\u043F\u0430\u0434\u0430\u044E\u0442 \u0441 \u0434\u0435\u0439\u0441\u0442\u0432\u0443\u044E\u0449\u0438\u043C\u0438 \u0423\u041F.");
            for (int i = 2; i < highEntry; i++)
                Require((U32(catalog, i * 64) & 0x80000000) == 0 || entries.Contains(i), "\u0435\u0441\u0442\u044C \u0434\u0435\u0439\u0441\u0442\u0432\u0443\u044E\u0449\u0438\u0435 \u0437\u0430\u043F\u0438\u0441\u0438 \u0432\u043D\u0435 \u043A\u043E\u0440\u043D\u044F; \u043E\u0431\u043D\u043E\u0432\u043B\u0435\u043D\u0438\u0435 \u043E\u0441\u0442\u0430\u043D\u043E\u0432\u043B\u0435\u043D\u043E.");
            return image;
        }
    }

    public static FanucProgram FromNc(string path, string groupName)
    {
        Require(new FileInfo(path).Length <= MaxText, "\u0423\u041F \u043F\u0440\u0435\u0432\u044B\u0448\u0430\u0435\u0442 512 \u041C\u0411.");
        byte[] raw = File.ReadAllBytes(path);
        int offset = raw.Length >= 3 && raw[0] == 0xef && raw[1] == 0xbb && raw[2] == 0xbf ? 3 : 0;
        for (int i = offset; i < raw.Length; i++)
            Require(raw[i] == 9 || raw[i] == 10 || raw[i] == 13 || (raw[i] >= 32 && raw[i] <= 126),
                "\u0423\u041F \u00AB" + groupName + "\u00BB \u0441\u043E\u0434\u0435\u0440\u0436\u0438\u0442 \u043D\u0435-ASCII \u0441\u0438\u043C\u0432\u043E\u043B\u044B. \u0418\u0441\u043F\u0440\u0430\u0432\u044C\u0442\u0435 \u043A\u043E\u0434\u0438\u0440\u043E\u0432\u043A\u0443/\u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0438 \u0432 \u043F\u043E\u0441\u0442\u0435; \u0442\u0435\u043A\u0441\u0442 \u0430\u0432\u0442\u043E\u043C\u0430\u0442\u0438\u0447\u0435\u0441\u043A\u0438 \u043D\u0435 \u043F\u043E\u0434\u043C\u0435\u043D\u044F\u0435\u0442\u0441\u044F.");
        string text = Encoding.ASCII.GetString(raw, offset, raw.Length - offset).Replace("\r\n", "\n").Replace('\r', '\n');
        Match header = Regex.Match(text, @"\A[ \t\n]*(?:%[ \t]*\n[ \t\n]*)?O([0-9]{1,8})(?=[ \t\n(]|$)");
        Require(header.Success, "\u0432 \u043D\u0430\u0447\u0430\u043B\u0435 \u00AB" + groupName + "\u00BB \u043D\u0443\u0436\u0435\u043D \u043D\u043E\u043C\u0435\u0440 O1\u2026O99999999 (\u043E\u0434\u043D\u0430 \u0423\u041F \u0432 \u0444\u0430\u0439\u043B\u0435).");
        uint number = UInt32.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture);
        Require(number != 0, "\u043D\u043E\u043C\u0435\u0440 O0 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u0442\u0441\u044F.");
        Match namedNumber = Regex.Match(groupName, @"^O([0-9]{1,8})$", RegexOptions.IgnoreCase);
        if (namedNumber.Success)
            Require(UInt32.Parse(namedNumber.Groups[1].Value, CultureInfo.InvariantCulture) == number,
                "\u043F\u0430\u043F\u043A\u0430 \u00AB" + groupName + "\u00BB, \u043D\u043E \u0432\u043D\u0443\u0442\u0440\u0438 \u0423\u041F \u2014 O" + number + ". \u0418\u0441\u043F\u0440\u0430\u0432\u044C\u0442\u0435 \u043D\u043E\u043C\u0435\u0440 \u0432 \u043F\u043E\u0441\u0442\u0435.");
        string body = text.Substring(header.Length);
        // Remove only the O-line separator and the external tape delimiter.
        int p = 0; while (p < body.Length && (body[p] == ' ' || body[p] == '\t')) p++;
        if (p < body.Length && body[p] == '\n') body = body.Substring(p + 1);
        Match closing = Regex.Match(body, @"(?m)^[ \t]*%[ \t\n]*\z");
        if (closing.Success) body = body.Substring(0, closing.Index);
        Require(body.Length > 0, "\u043F\u0443\u0441\u0442\u043E\u0439 \u0442\u0435\u043A\u0441\u0442 \u0423\u041F.");
        if (!body.EndsWith("\n", StringComparison.Ordinal)) body += "\n";
        bool comment = false; StringBuilder outside = new StringBuilder(), normalized = new StringBuilder();
        const string codeCharacters = "\n#&*+,-./0123456789:<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]_abcdefghijklmnopqrstuvwxyz";
        const string commentCharacters = "\n \"#$&'*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]_abcdefghijklmnopqrstuvwxyz";
        foreach (char c in body)
        {
            if (c == '(') { Require(!comment, "\u0432\u043B\u043E\u0436\u0435\u043D\u043D\u044B\u0435 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0438 \u043D\u0435 \u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u044E\u0442\u0441\u044F."); comment = true; outside.Append(' '); normalized.Append(c); }
            else if (c == ')') { Require(comment, "\u043B\u0438\u0448\u043D\u044F\u044F \u0437\u0430\u043A\u0440\u044B\u0432\u0430\u044E\u0449\u0430\u044F \u0441\u043A\u043E\u0431\u043A\u0430."); comment = false; outside.Append(' '); normalized.Append(c); }
            else if (comment)
            {
                // Match Memory Card Program Tool v4 import conventions.
                // Tabs/percent are omitted; line breaks inside a comment become semicolons.
                if (c == '\t' || c == '%') continue;
                Require(commentCharacters.IndexOf(c) >= 0, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u044B\u0439 \u0441\u0438\u043C\u0432\u043E\u043B \u0432 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0438: " + c);
                normalized.Append(c == '\n' ? ';' : c); outside.Append(' ');
            }
            else
            {
                if (c == ' ' || c == '\t') continue;
                Require(c != '%', "\u043D\u0430\u0439\u0434\u0435\u043D \u0432\u043D\u0443\u0442\u0440\u0435\u043D\u043D\u0438\u0439 %, \u0432\u043E\u0437\u043C\u043E\u0436\u043D\u043E, \u0432 \u0444\u0430\u0439\u043B\u0435 \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u0423\u041F.");
                Require(codeCharacters.IndexOf(c) >= 0, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u044B\u0439 \u0441\u0438\u043C\u0432\u043E\u043B \u0432\u043D\u0435 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u044F: " + c);
                outside.Append(c); normalized.Append(c);
            }
        }
        Require(!comment, "\u043D\u0435\u0437\u0430\u043A\u0440\u044B\u0442\u044B\u0439 \u043A\u043E\u043C\u043C\u0435\u043D\u0442\u0430\u0440\u0438\u0439.");
        Require(!Regex.IsMatch(outside.ToString(), @"(?m)^[ \t]*(?:O[0-9]|:[0-9]|<)", RegexOptions.IgnoreCase), "\u0432 \u0444\u0430\u0439\u043B\u0435 \u043D\u0435\u0441\u043A\u043E\u043B\u044C\u043A\u043E \u043D\u043E\u043C\u0435\u0440\u043E\u0432/\u0438\u043C\u0435\u043D \u043F\u0440\u043E\u0433\u0440\u0430\u043C\u043C.");
        FanucProgram result = new FanucProgram(); result.Number = number;
        result.Body = Encoding.ASCII.GetBytes(normalized.ToString());
        DateTime time = File.GetLastWriteTime(path);
        Require(time.Year >= 2000 && time.Year <= 2096, "\u043D\u0435\u043F\u043E\u0434\u0434\u0435\u0440\u0436\u0438\u0432\u0430\u0435\u043C\u0430\u044F \u0434\u0430\u0442\u0430 \u0423\u041F.");
        result.Stamp = (uint)(((time.Year - 2000) << 25) | (time.Month << 21) | (time.Day << 16) |
            (time.Hour << 11) | (time.Minute << 5) | (time.Second / 2));
        return result;
    }

    public static FanucImage Combine(FanucImage existing, List<FanucProgram> incoming)
    {
        FanucImage result = new FanucImage();
        if (existing != null)
        { result.CapacityBlocks = existing.CapacityBlocks; result.Serial = existing.Serial; result.Programs.AddRange(existing.Programs); }
        HashSet<uint> seen = new HashSet<uint>();
        foreach (FanucProgram item in incoming)
        {
            Require(seen.Add(item.Number), "\u0432 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0445 \u043F\u0430\u043F\u043A\u0430\u0445 \u043E\u0434\u0438\u043D\u0430\u043A\u043E\u0432\u044B\u0439 \u043D\u043E\u043C\u0435\u0440 " + item.Name + ".");
            int at = result.Programs.FindIndex(delegate(FanucProgram p) { return p.Number == item.Number; });
            if (at < 0) result.Programs.Add(item); else result.Programs[at] = item;
        }
        Require(result.Programs.Count <= MaxPrograms, "\u043F\u043E\u043B\u0443\u0447\u0438\u043B\u043E\u0441\u044C \u0431\u043E\u043B\u044C\u0448\u0435 63 \u0423\u041F. \u0420\u0430\u0437\u0434\u0435\u043B\u0438\u0442\u0435 \u0438\u0445 \u043D\u0430 \u043A\u043E\u043D\u0442\u0435\u0439\u043D\u0435\u0440\u044B.");
        return result;
    }

    public static int CapacityForMB(int sizeMB)
    {
        Require(sizeMB >= 1 && sizeMB <= 2048, "SizeMB \u0434\u043E\u043B\u0436\u0435\u043D \u0431\u044B\u0442\u044C \u043E\u0442 1 \u0434\u043E 2048.");
        // Same nominal program-size conversion and 2 GB ceiling as FANUC v4.
        // 1 MB remains accepted for compatibility with an existing v1.5 INI.
        return (int)Math.Min(0x3ffe08L, 1 + ((long)sizeMB * 1048576 - 466 + 499) / 500);
    }
    public static long FileLengthForMB(int sizeMB)
    { return DataOffset + 512L * CapacityForMB(sizeMB); }

    public static void Write(string path, FanucImage image, int sizeMB)
    {
        Require(image.Programs.Count > 0 && image.Programs.Count <= MaxPrograms, "\u043D\u0443\u0436\u043D\u043E \u043E\u0442 1 \u0434\u043E 63 \u0423\u041F.");
        int capacity = CapacityForMB(sizeMB);
        long textLength = 0; int used = 0;
        HashSet<uint> numbers = new HashSet<uint>();
        foreach (FanucProgram p in image.Programs)
        {
            Require(p.Number > 0 && p.Number <= 99999999 && numbers.Add(p.Number) && p.Body != null && p.Body.Length > 0, "\u043D\u0435\u0432\u0435\u0440\u043D\u0430\u044F \u0438\u043B\u0438 \u043F\u043E\u0432\u0442\u043E\u0440\u043D\u0430\u044F \u0437\u0430\u043F\u0438\u0441\u044C \u0423\u041F.");
            textLength += p.Body.Length; used = checked(used + BlocksFor(p.Body.Length));
        }
        Require(textLength <= MaxText, "\u0441\u0443\u043C\u043C\u0430\u0440\u043D\u044B\u0439 \u0442\u0435\u043A\u0441\u0442 \u0423\u041F \u043F\u0440\u0435\u0432\u044B\u0448\u0430\u0435\u0442 512 \u041C\u0411.");
        Require(used <= capacity, "\u0423\u041F \u043D\u0435 \u043F\u043E\u043C\u0435\u0449\u0430\u044E\u0442\u0441\u044F \u0432 \u0432\u044B\u0431\u0440\u0430\u043D\u043D\u044B\u0435 " + sizeMB + " \u041C\u0411 (\u043D\u0443\u0436\u043D\u043E " + used + " \u0431\u043B\u043E\u043A\u043E\u0432, \u0434\u043E\u0441\u0442\u0443\u043F\u043D\u043E " + capacity + "). \u0412\u044B\u0431\u0435\u0440\u0438\u0442\u0435 \u0431\u043E\u043B\u044C\u0448\u0438\u0439 \u0440\u0430\u0437\u043C\u0435\u0440 BIN. \u041A\u043E\u043D\u0435\u0447\u043D\u044B\u0435 \u0444\u0430\u0439\u043B\u044B \u043D\u0435 \u0438\u0437\u043C\u0435\u043D\u0435\u043D\u044B.");
        Require(DataOffset + 512L * capacity <= 2147483648L, "\u043A\u043E\u043D\u0442\u0435\u0439\u043D\u0435\u0440 \u043F\u0440\u0435\u0432\u044B\u0441\u0438\u0442 2 \u0413\u0411.");
        uint serial = image.Serial;
        if (serial == 0) serial = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0) & 0x7fff7fff;
        byte[] header = new byte[DataOffset];
        Put32(header, 0, 0x336699cc); Put32(header, 4, serial); Put32(header, 8, 65);
        Put32(header, 12, (uint)capacity); Put32(header, 16, (uint)used); Put32(header, 24, (uint)used);
        Put32(header, 28, (uint)(image.Programs.Count + 2)); Put32(header, 36, (uint)(image.Programs.Count + 2));
        Put32(header, 512, 0x336699cc); Put32(header, 516, serial);
        Put32(header, 0x440, 0xa0000000); Put32(header, 0x44c, 2);
        int first = 0;
        for (int i = 0; i < image.Programs.Count; i++)
        {
            FanucProgram p = image.Programs[i]; int o = 0x400 + (i + 2) * 64;
            Put32(header, o, 0xe0000000); Put32(header, o + 8, (uint)(i + 1));
            Put32(header, o + 12, i + 1 == image.Programs.Count ? 0U : (uint)(i + 3));
            Put32(header, o + 16, (uint)first); Put32(header, o + 24, p.Stamp); Put32(header, o + 28, p.Number);
            byte[] name = Encoding.ASCII.GetBytes(p.Name); Buffer.BlockCopy(name, 0, header, o + 32, name.Length);
            first += BlocksFor(p.Body.Length);
        }
        using (FileStream f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            f.SetLength(DataOffset + 512L * capacity); f.Write(header, 0, header.Length);
            int absolute = 0;
            foreach (FanucProgram p in image.Programs)
            {
                int count = BlocksFor(p.Body.Length), consumed = 0;
                for (int i = 0; i < count; i++, absolute++)
                {
                    byte[] block = new byte[512]; int start = i == 0 ? 28 : 12;
                    int n = Math.Min(p.Body.Length - consumed, i == 0 ? 466 : 500);
                    Put32(block, 0, i == 0 ? 0U : UInt32.MaxValue); Put32(block, 4, i + 1 == count ? 0U : 1U);
                    Put16(block, 8, n + (i == 0 ? 9 : 0));
                    if (i == 0) { Put32(block, 12, (uint)(count - 1)); Put32(block, 16, (uint)count); }
                    Buffer.BlockCopy(p.Body, consumed, block, start, n); consumed += n;
                    block[10] = Checksum(block, absolute); f.Write(block, 0, block.Length);
                }
            }
            f.Flush(true);
        }
        FanucImage verify = Read(path);
        Require(verify.Programs.Count == image.Programs.Count, "\u043F\u0440\u043E\u0432\u0435\u0440\u043A\u0430 \u0441\u043E\u0437\u0434\u0430\u043D\u043D\u043E\u0433\u043E \u043A\u0430\u0442\u0430\u043B\u043E\u0433\u0430 \u043D\u0435 \u043F\u0440\u043E\u0448\u043B\u0430.");
        for (int i = 0; i < image.Programs.Count; i++)
        {
            FanucProgram a = image.Programs[i], b = verify.Programs[i];
            Require(a.Number == b.Number && a.Stamp == b.Stamp && BytesEqual(a.Body, b.Body), "\u043E\u0431\u0440\u0430\u0442\u043D\u043E\u0435 \u0447\u0442\u0435\u043D\u0438\u0435 \u0438\u0437\u043C\u0435\u043D\u0438\u043B\u043E \u0441\u043E\u0434\u0435\u0440\u0436\u0438\u043C\u043E\u0435 \u0423\u041F.");
        }
    }
    public static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
