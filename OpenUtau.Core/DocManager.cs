using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Editing;
using OpenUtau.Core.Util;
using Serilog;

namespace OpenUtau.Core {
    public struct ValidateOptions {
        public bool SkipTiming;
        public Guid? PartId;

        public Guid? TargetPartId => PartId;
    }

    public class DocManager : SingletonBase<DocManager> {
        DocManager() {
            InstallProject(Format.Udx.Create());
        }


        private Thread mainThread;
        private bool hasUiPoster;

        public int playPosTick = 0;
        public int rangeStartTick = 0;
        public int rangeEndTick = 0;

        private readonly List<WarningNotification> warnings = new List<WarningNotification>();
        public IReadOnlyList<WarningNotification> Warnings => warnings;

        public bool HasUiHost => Volatile.Read(ref mainThread) != null;
        /// <summary>
        /// Set by the app to run an action at the start of the next frame, so
        /// commands validate once per frame (see <see cref="QueueValidate"/>).
        /// </summary>
        public Action<Action>? RequestFrame { get; set; }

        private void InstallProject(Doc.ProjectDoc project) {
            var session = Execution.AppSession.Current;
            session.DocStore.Publish(Doc.ProjectDocReducers.RecomputeMuted(project));
        }

        private void ApplyDocEditCommand(DocEditCommand docCmd) {
            var before = ProjectDoc;
            var after = docCmd.Reduce(before);
            if (!ReferenceEquals(before, after)) {
                PublishReducedDoc(after);
            }
        }

        private void PublishReducedDoc(Doc.ProjectDoc reduced) {
            var session = Execution.AppSession.Current;
            // Muted follows from every track's Mute and Solo, whatever edit changed them.
            session.DocStore.Publish(Doc.ProjectDocReducers.RecomputeMuted(reduced));
        }

        /// <summary>
        /// Test seam: when set, commands are routed here instead of the normal
        /// main-thread post/execute path.
        /// </summary>
        internal Action<UCommand> CommandSink { get; set; }

        /// <summary>
        /// Test seam: installs a project without the load notification; returns the
        /// previous one for restoration.
        /// </summary>
        internal Doc.ProjectDoc TakeProjectForTest(Doc.ProjectDoc project) {
            var previous = ProjectDoc;
            InstallProject(project);
            return previous;
        }
        public Doc.ProjectDoc ProjectDoc => Execution.AppSession.Current.DocStore.Doc;
        public bool HasOpenUndoGroup => undoGroup != null;
        public List<Doc.PartDoc>? PartsClipboard { get; set; }
        public List<Doc.NoteDoc>? NotesClipboard { get; set; }
        public List<Type> ExternalBatchEditTypes { get; private set; } = new List<Type>();

        public void Initialize(Thread mainThread, Action<Action>? postToUi = null) {
            AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler((sender, args) => {
                CrashSave();
            });
            Execution.ThreadGuard.SetUiThread(mainThread);
            Execution.AppSession.Current.Lanes.ConfigureUi(mainThread, postToUi);
            Volatile.Write(ref hasUiPoster, postToUi != null);
            Volatile.Write(ref this.mainThread, mainThread);
        }

        #region Command Queue

        readonly Doc.DocUndoStack undoStack = new Doc.DocUndoStack();
        UCommandGroup? undoGroup = null;
        // Validation owed by the commands since the last frame, merged into one.
        ValidateOptions? pendingValidate;
        long savedEntryId = 0;
        long autosavedEntryId = 0;
        public bool Recovered { get; set; } = false; // Flag to not overwrite backup file

        public bool ChangesSaved {
            get {
                var doc = ProjectDoc;
                return (doc.Saved || (doc.Tracks.Length <= 1 && doc.Parts.Length == 0)) &&
                    undoStack.CurrentEntryId == savedEntryId &&
                    !Recovered;
            }
        }


        private readonly Lazy<Execution.KeyedCoalescer<string>> autoSaveCoalescer =
            new Lazy<Execution.KeyedCoalescer<string>>(
                () => new Execution.KeyedCoalescer<string>(Execution.AppSession.Current.Lanes.Save));

        private static string ResolveBackupPath(Doc.ProjectDoc doc, string suffix, out string filename) {
            bool untitled = string.IsNullOrEmpty(doc.FilePath);
            if (untitled) {
                Directory.CreateDirectory(PathManager.Inst.BackupsPath);
            }
            string dir = untitled
                ? PathManager.Inst.BackupsPath
                : Path.GetDirectoryName(doc.FilePath);
            filename = untitled
                ? "Untitled"
                : Path.GetFileNameWithoutExtension(doc.FilePath);
            return Path.Join(dir, filename + suffix);
        }

        public async Task<bool> SaveProjectAsync(string? path = null) {
            Execution.ThreadGuard.AssertUi();
            var currentDoc = ProjectDoc;
            string targetPath = string.IsNullOrEmpty(path) ? currentDoc.FilePath : path;
            if (string.IsNullOrEmpty(targetPath)) {
                return false;
            }
            long capturedEntryId = undoStack.CurrentEntryId;
            var docToSave = currentDoc.FilePath == targetPath
                ? currentDoc
                : currentDoc with { FilePath = targetPath };
            try {
                await Execution.AppSession.Current.Lanes.RunAsync(Format.Udx.SaveProjectWorkUnit.Shared, (targetPath, docToSave)).ConfigureAwait(false);
            } catch (Exception ex) {
                var e = new MessageCustomizableException($"Failed to save dnx: {targetPath}", $"<translate:errors.failed.save>: {targetPath}", ex);
                ExecuteCmd(new ErrorMessageNotification(e));
                return false;
            }

            await Execution.AppSession.Current.Lanes.Ui.RunAsync(() => {
                Execution.ThreadGuard.AssertUi();
                var latest = ProjectDoc;
                if (latest.FilePath != targetPath || !latest.Saved) {
                    PublishReducedDoc(latest with { FilePath = targetPath, Saved = true });
                }
                Recovered = false;
                savedEntryId = capturedEntryId;
                autosavedEntryId = capturedEntryId;
                Preferences.Default.RecoveryPath = string.Empty;
                Preferences.Save();
                Publish(new SaveProjectNotification(targetPath));
            }).ConfigureAwait(false);
            return true;
        }

        private void CrashSave() {
            try {
                var doc = Execution.AppSession.Current.DocStore.Doc;
                if (doc.Id == Guid.Empty) {
                    Log.Warning("Crash save project is empty.");
                    return;
                }
                string backup = ResolveBackupPath(doc, "-backup.dnx", out _);
                Log.Information($"Saving backup {backup}.");
                Format.Udx.Save(backup, doc);
                Preferences.Default.RecoveryPath = backup;
                Preferences.Save();
                Log.Information($"Saved backup {backup}.");
            } catch (Exception e) {
                Log.Error(e, "Save backup failed.");
            }
        }

        /// <returns>Returns translatable key for progress bar, or empty string.</returns>
        public string AutoSave() {
            if (undoStack.CurrentEntryId == autosavedEntryId) {
                return string.Empty;
            }
            Doc.PublishedDoc published;
            string backup;
            long capturedEntryId;
            try {
                published = Execution.AppSession.Current.DocStore.Current;
                if (published.Doc.Id == Guid.Empty) {
                    return string.Empty;
                }
                backup = ResolveBackupPath(published.Doc, "-autosave.dnx", out string filename);
                if (filename.EndsWith("-autosave")) {
                    Log.Information("Editing autosave file, not autosaving.");
                    return "errors.failed.autosave.isautosavefile";
                }
                capturedEntryId = undoStack.CurrentEntryId;
            } catch (Exception e) {
                Log.Error(e, "Failed to prepare autosave.");
                return string.Empty;
            }

            var doc = published.Doc;
            var capturedProjectId = doc.Id;
            _ = autoSaveCoalescer.Value.EnqueueAsync("autosave", published.Version, async ct => {
                try {
                    Log.Information($"Autosave {backup}.");
                    await Execution.AppSession.Current.Lanes.RunAsync(Format.Udx.SaveProjectWorkUnit.Shared, (backup, doc), ct).ConfigureAwait(false);
                    if (Execution.AppSession.Current.DocStore.Doc.Id != capturedProjectId) {
                        return;
                    }
                    Preferences.Default.RecoveryPath = backup;
                    Preferences.Save();
                    Log.Information($"Autosaved {backup}.");
                    await Execution.AppSession.Current.Lanes.Ui.RunAsync(() => {
                        if (ProjectDoc.Id == capturedProjectId) {
                            autosavedEntryId = capturedEntryId;
                        }
                    }).ConfigureAwait(false);
                } catch (OperationCanceledException) {
                    throw;
                } catch (Exception e) {
                    Log.Error(e, $"Failed to autosave: {backup}");
                }
            });
            return string.Empty;
        }

        private void ValidateProjectInternal(ValidateOptions options) {
            var doc = ProjectDoc;
            if (!options.SkipTiming) {
                var updated = SyncWavePartDurations(doc, options.TargetPartId);
                if (!ReferenceEquals(updated, doc)) {
                    PublishReducedDoc(updated);
                    doc = updated;
                }
            }
        }

        private static Doc.ProjectDoc SyncWavePartDurations(Doc.ProjectDoc doc, Guid? targetPartId) {
            var next = doc;
            for (int i = 0; i < doc.Parts.Length; i++) {
                if (doc.Parts[i] is not Doc.WavePartDoc wp) {
                    continue;
                }
                if (targetPartId != null && wp.Id != targetPartId.Value) {
                    continue;
                }
                if (wp.FileDurationMs <= 0) {
                    continue;
                }
                double fileStartMs = doc.TimeAxis.TickPosToMsPos(wp.Position - wp.Skip);
                int fileEnd = doc.TimeAxis.MsPosToTickPos(fileStartMs + wp.FileDurationMs);
                int newDur = fileEnd - wp.Trim - wp.Position;
                if (newDur <= 0) {
                    newDur = wp.GetMinDurTick(doc);
                }
                if (newDur > 0 && newDur != wp.Duration) {
                    next = Doc.ProjectDocReducers.ResizePart(next, wp.Id, newDur);
                }
            }
            return next;
        }

        // Every validate path: refresh wave part durations.
        private void ValidateAndRefresh() {
            // A full validate covers anything pending.
            pendingValidate = null;
            ValidateProjectInternal(new ValidateOptions());
        }

        public void Post(UCommand cmd) {
            if (CommandSink != null) {
                CommandSink(cmd);
                return;
            }
            Execution.AppSession.Current.Lanes.Ui.TryPost(() => ExecuteCmd(cmd));
        }

        public void ExecuteCmd(UCommand cmd) {
            if (CommandSink != null) {
                CommandSink(cmd);
                return;
            }
            var uiThread = Volatile.Read(ref mainThread);
            if (uiThread != null && uiThread != Thread.CurrentThread && Volatile.Read(ref hasUiPoster)) {
                if (!(cmd is ProgressBarNotification)) {
                    Log.Warning($"{cmd} not on main thread");
                }
                Execution.AppSession.Current.Lanes.Ui.TryPost(() => ExecuteCmd(cmd));
                return;
            }
            Execution.ThreadGuard.AssertUi();
            if (cmd is UNotification) {
                if (cmd is SaveProjectNotification saveProjectNotif) {
                    _ = SaveProjectAsync(saveProjectNotif.Path);
                    return;
                } else if (cmd is LoadProjectNotification notification) {
                    undoStack.Clear();
                    undoGroup = null;
                    pendingValidate = null;
                    savedEntryId = 0;
                    autosavedEntryId = 0;
                    if (autoSaveCoalescer.IsValueCreated) {
                        autoSaveCoalescer.Value.CancelAll();
                    }
                    InstallProject(notification.project);
                    playPosTick = 0;
                    rangeStartTick = 0;
                    rangeEndTick = 0;
                    ValidateProjectInternal(new ValidateOptions());
                } else if (cmd is SetPlayPosTickNotification setPlayPosTickNotif) {
                    playPosTick = setPlayPosTickNotif.playPosTick;
                } else if (cmd is SetRangeSelectionNotification setRange) {
                    rangeStartTick = setRange.startTick;
                    rangeEndTick = setRange.endTick;
                } else if (cmd is WarningNotification warning) {
                    warnings.RemoveAll(w => w.Key == warning.Key);
                    warnings.Add(warning);
                } else if (cmd is ClearWarningsNotification clearWarnings) {
                    warnings.RemoveAll(w => clearWarnings.key == null || w.Key == clearWarnings.key);
                } else if (cmd is ValidateProjectNotification) {
                    ValidateAndRefresh();
                }
                Publish(cmd);
                if (!cmd.Silent) {
                    Log.Information($"Publish notification {cmd}");
                }
                return;
            }
            if (undoGroup == null) {
                Log.Error($"No active UndoGroup {cmd}");
                return;
            }
            if (cmd is not DocEditCommand docCmd) {
                throw new InvalidOperationException($"Unsupported command type: {cmd.GetType().Name}");
            }
            undoGroup.Commands.Add(docCmd);
            ApplyDocEditCommand(docCmd);
            if (!docCmd.Silent) {
                // A drag runs one command per pointer move; EndUndoGroup logs the
                // group once at Information level.
                Log.Debug("ExecuteCmd {Command}", docCmd);
            }
            Publish(docCmd);
            if (!undoGroup.DeferValidate && !docCmd.SkipsValidation) {
                QueueValidate(docCmd.ValidateOptions);
            }
        }

        /// <summary>
        /// Applies a pure <see cref="Doc.ProjectDoc"/> reducer directly as the authoritative write,
        /// publishes the resulting snapshot to <see cref="Doc.DocStore"/>, and records the snapshot
        /// transition on <see cref="Doc.DocUndoStack"/>.
        /// </summary>
        public bool ExecuteDocEdit(
            Func<Doc.ProjectDoc, Doc.ProjectDoc> reducer,
            string? nameKey = null,
            ValidateOptions? validateOptions = null,
            UCommand? notification = null) {
            ArgumentNullException.ThrowIfNull(reducer);
            Execution.ThreadGuard.AssertUi();
            FlushValidation();
            var before = ProjectDoc;
            var after = reducer(before);
            if (ReferenceEquals(before, after)) {
                return false;
            }
            PublishReducedDoc(after);
            if (undoGroup != null) {
                undoGroup.HasDirectDocEdits = true;
                undoStack.Record(before, after, nameKey);
                if (notification != null) {
                    Publish(notification);
                }
                if (!undoGroup.DeferValidate) {
                    QueueValidate(validateOptions ?? default);
                }
            } else {
                if (validateOptions != null) {
                    ValidateProjectInternal(validateOptions.Value);
                } else {
                    ValidateAndRefresh();
                }
                undoStack.Record(before, ProjectDoc, nameKey);
                Publish(notification ?? new ValidateProjectNotification());
            }
            return true;
        }

        /// <summary>
        /// The commands of a group in order of first appearance, with repeats
        /// counted, e.g. "Move 1 notes x85, Change 1 notes duration x3".
        /// </summary>
        static string DescribeCommands(List<UCommand> commands) {
            var counts = new Dictionary<string, int>();
            var order = new List<string>();
            foreach (var cmd in commands) {
                string name = cmd.ToString() ?? cmd.GetType().Name;
                if (counts.TryGetValue(name, out int n)) {
                    counts[name] = n + 1;
                } else {
                    counts[name] = 1;
                    order.Add(name);
                }
            }
            return string.Join(", ", order.Select(name => counts[name] > 1 ? $"{name} x{counts[name]}" : name));
        }

        /// <summary>
        /// Validates after a command at the start of the next frame, together with
        /// any other commands before it. A drag runs a command on every pointer move,
        /// often faster than the screen refreshes, and validating costs far more than
        /// the command itself, so validating once per frame keeps the UI responsive.
        /// </summary>
        void QueueValidate(ValidateOptions options) {
            if (RequestFrame == null) {
                ValidateProjectInternal(options);
                return;
            }
            if (pendingValidate is ValidateOptions pending) {
                pendingValidate = Merge(pending, options);
            } else {
                pendingValidate = options;
                RequestFrame(FlushValidation);
            }
        }

        /// <summary>Runs the validation owed by queued commands, if any.</summary>
        public void FlushValidation() {
            if (pendingValidate is ValidateOptions options) {
                pendingValidate = null;
                ValidateProjectInternal(options);
            }
        }

        /// <summary>Validation that covers both: skip a step only if both skip it.</summary>
        static ValidateOptions Merge(ValidateOptions a, ValidateOptions b) {
            var aId = a.TargetPartId;
            var bId = b.TargetPartId;
            return new ValidateOptions {
                SkipTiming = a.SkipTiming && b.SkipTiming,
                PartId = aId == bId ? aId : null,
            };
        }

        public void StartUndoGroup(string? nameKey = null, bool deferValidate = false) {
            if (undoGroup != null) {
                Log.Error("undoGroup already started");
                EndUndoGroup();
            }
            undoStack.BeginGroup(ProjectDoc, nameKey);
            undoGroup = new UCommandGroup(nameKey, deferValidate);
            Log.Debug("undoGroup started");
        }

        public void EndUndoGroup() {
            if (undoGroup == null) {
                Log.Error("No active undoGroup to end.");
                return;
            }
            FlushValidation();
            bool hasCommands = undoGroup.Commands.Count > 0;
            if (undoGroup.DeferValidate) {
                ValidateAndRefresh();
            }
            if (hasCommands) {
                undoGroup.Merge();
                Log.Information("Undo group {Name}: {Commands}", undoGroup.NameKey, DescribeCommands(undoGroup.Commands));
                undoStack.CommitGroup(ProjectDoc, tag: undoGroup, recordIfUnchanged: true);
            } else if (undoGroup.HasDirectDocEdits) {
                undoStack.CommitGroup(ProjectDoc);
            } else {
                undoStack.RollbackGroup();
            }
            undoGroup = null;
        }

        /// <summary>
        /// Applies a pure <see cref="Doc.ProjectDoc"/> reducer without recording undo.
        /// Still notifies subscribers and runs validation if specified.
        /// </summary>
        public void ApplyTransientDocEdit(
            Func<Doc.ProjectDoc, Doc.ProjectDoc> reducer,
            ValidateOptions? validateOptions = null,
            bool notify = true) {
            ArgumentNullException.ThrowIfNull(reducer);
            var uiThread = Volatile.Read(ref mainThread);
            if (uiThread != null && uiThread != Thread.CurrentThread && Volatile.Read(ref hasUiPoster)) {
                Execution.AppSession.Current.Lanes.Ui.TryPost(() => ApplyTransientDocEdit(reducer, validateOptions, notify));
                return;
            }
            Execution.ThreadGuard.AssertUi();
            try {
                var before = ProjectDoc;
                var after = reducer(before);
                if (ReferenceEquals(before, after)) {
                    return;
                }
                PublishReducedDoc(after);
                if (validateOptions != null) {
                    ValidateProjectInternal(validateOptions.Value);
                }
                if (notify) {
                    Publish(new ValidateProjectNotification());
                }
            } finally {
            }
        }

        /// <summary>
        /// Apply commands without recording undo. Still notifies subscribers.
        /// </summary>
        public void ApplyTransient(IEnumerable<UCommand> commands, ValidateOptions? validateOptions = null) {
            var uiThread = Volatile.Read(ref mainThread);
            if (uiThread != null && uiThread != Thread.CurrentThread && Volatile.Read(ref hasUiPoster)) {
                Execution.AppSession.Current.Lanes.Ui.TryPost(() => ApplyTransient(commands, validateOptions));
                return;
            }
            var commandList = commands.ToList();
            try {
                foreach (var cmd in commandList) {
                    if (cmd is not DocEditCommand docCmd) {
                        throw new InvalidOperationException($"Unsupported command type: {cmd.GetType().Name}");
                    }
                    ApplyDocEditCommand(docCmd);
                    Publish(docCmd);
                }
                if (validateOptions != null) {
                    ValidateProjectInternal(validateOptions.Value);
                }
            } finally {
            }
        }

        /// <summary>
        /// Records one undo step for an edit that was previewed live without undo steps, such as the
        /// MixFx rack while its window is open. <paramref name="undoPreview"/> gives the document as it
        /// was before the preview; <paramref name="command"/> is published now and on undo and redo,
        /// so views refresh as for any other edit. False when there is nothing to record.
        /// </summary>
        public bool RecordPreviewedEdit(
                Func<Doc.ProjectDoc, Doc.ProjectDoc> undoPreview, DocEditCommand command, string nameKey) {
            ArgumentNullException.ThrowIfNull(undoPreview);
            ArgumentNullException.ThrowIfNull(command);
            Execution.ThreadGuard.AssertUi();
            if (undoGroup != null) {
                Log.Error("RecordPreviewedEdit inside an undo group.");
                return false;
            }
            FlushValidation();
            var current = ProjectDoc;
            var before = undoPreview(current);
            if (ReferenceEquals(before, current)) {
                return false;
            }
            var group = new UCommandGroup(nameKey, deferValidate: false);
            group.Commands.Add(command);
            undoStack.Record(before, current, nameKey, group);
            Publish(command);
            return true;
        }

        public void RollBackUndoGroup() {
            if (undoGroup == null) {
                Log.Error("No active undoGroup to rollback.");
                return;
            }
            var currentDoc = ProjectDoc;
            var rollbackDoc = undoStack.RollbackGroup();
            if (rollbackDoc != null) {
                rollbackDoc = Doc.ProjectDocReducers.CarryOverNonUndoableState(rollbackDoc, currentDoc);
            }
            if (rollbackDoc != null && !ReferenceEquals(rollbackDoc, currentDoc)) {
                PublishReducedDoc(rollbackDoc);
                ValidateAndRefresh();
                for (int i = undoGroup.Commands.Count - 1; i >= 0; i--) {
                    Publish(undoGroup.Commands[i], true);
                }
                if (undoGroup.Commands.Count == 0 || undoGroup.HasDirectDocEdits) {
                    Publish(new ValidateProjectNotification(), true);
                }
            }
            if (undoGroup.Commands.Count > 0) {
                    undoGroup.Commands.Clear();
            }
            undoGroup.HasDirectDocEdits = false;
            undoStack.BeginGroup(ProjectDoc, undoGroup.NameKey);
        }

        public void Undo() {
            FlushValidation();
            if (!undoStack.TryUndoEntry(out var entry)) {
                return;
            }
            RestoreSnapshotEntry(entry.After, entry.Before, entry.Tag as UCommandGroup, isUndo: true);
        }

        public void Redo() {
            FlushValidation();
            if (!undoStack.TryRedoEntry(out var entry)) {
                return;
            }
            RestoreSnapshotEntry(entry.Before, entry.After, entry.Tag as UCommandGroup, isUndo: false);
        }

        private void RestoreSnapshotEntry(Doc.ProjectDoc fromDoc, Doc.ProjectDoc toDoc, UCommandGroup? group, bool isUndo) {
            var groupCommands = group?.Commands;
            // Undo history holds whole snapshots; keep what was edited outside of it.
            PublishReducedDoc(Doc.ProjectDocReducers.CarryOverNonUndoableState(toDoc, ProjectDoc));
            ValidateAndRefresh();
            if (groupCommands != null && groupCommands.Count > 0) {
                if (isUndo) {
                    for (int i = groupCommands.Count - 1; i >= 0; i--) {
                        Publish(groupCommands[i], true);
                    }
                } else {
                    for (int i = 0; i < groupCommands.Count; i++) {
                        Publish(groupCommands[i]);
                    }
                }
            }
            if (groupCommands == null || groupCommands.Count == 0 || group!.HasDirectDocEdits) {
                Publish(new ValidateProjectNotification(), isUndo);
            }
        }

        public bool GetUndoState(out string? key) => undoStack.TryGetUndoName(out key);
        public bool GetRedoState(out string? key) => undoStack.TryGetRedoName(out key);

        # endregion

        # region Command Subscribers

        private readonly object lockObj = new object();
        private readonly List<ICmdSubscriber> subscribers = new List<ICmdSubscriber>();

        public void AddSubscriber(ICmdSubscriber sub) {
            lock (lockObj) {
                if (!subscribers.Contains(sub)) {
                    subscribers.Add(sub);
                }
            }
        }

        public void RemoveSubscriber(ICmdSubscriber sub) {
            lock (lockObj) {
                if (subscribers.Contains(sub)) {
                    subscribers.Remove(sub);
                }
            }
        }

        private void Publish(UCommand cmd, bool isUndo = false) {
            lock (lockObj) {
                foreach (var sub in subscribers) {
                    sub.OnNext(cmd, isUndo);
                }
            }
        }

        #endregion
    }
}
