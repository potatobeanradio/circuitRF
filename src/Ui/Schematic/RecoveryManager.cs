using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CircuitRF.Ui.Schematic;

/// <summary>
/// Manages the per-session recovery directory for dirty scratch documents.
///
/// Layout: LocalApplicationData/circuitRF/recovery/&lt;session-id&gt;/
///   Each dirty scratch doc is serialized as &lt;sanitized-name&gt;.csch (atomic write).
///   The session dir is created lazily on the first AutoSave call.
///
/// Lifecycle:
///   AutoSave   — called periodically for each dirty scratch doc (atomic write).
///   ClearDoc   — called when a scratch doc is saved/materialized (removes one file).
///   ClearSession — called on clean exit (removes the whole session dir). WorkspaceWindow.OnClosing
///                  calls it through WorkspaceViewModel.OnCleanExit on BOTH close paths — the
///                  save-prompt one and the nothing-was-dirty one.
///
/// At next launch, FindPriorSessions returns session dirs left by ungraceful exits.
/// LoadSession deserializes their .csch files for restore-offer.
/// </summary>
public sealed class RecoveryManager
{
    // Under the one per-user state directory, so a tool can redirect it (see CircuitRF.Ui.AppDataRoot).
    private static string RecoveryRoot => AppDataRoot.SubDir("recovery");

    /// <summary>Absolute path of this session's recovery directory.</summary>
    public string SessionDir { get; }

    /// <summary>
    /// Every session directory belonging to a manager alive in THIS process. A "prior session" means
    /// one left behind by an ungraceful exit, and a directory another live window is autosaving into
    /// is not that — offering to restore it would offer the user their own open work, from a session
    /// that has not ended.
    /// </summary>
    private static readonly HashSet<string> LiveSessionDirs =
        new(StringComparer.OrdinalIgnoreCase);

    public RecoveryManager()
    {
        // 12-char hex session id — collision-safe for a local app.
        var sessionId = Guid.NewGuid().ToString("N")[..12];
        SessionDir = Path.Combine(RecoveryRoot, sessionId);
        lock (LiveSessionDirs) LiveSessionDirs.Add(SessionDir);
    }

    // ── Write ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Atomically serializes one dirty scratch document to the recovery dir.
    /// Non-critical: silently swallows I/O errors so a failing autosave never
    /// interrupts editing.
    /// </summary>
    public void AutoSave(SchematicDocument doc)
    {
        try
        {
            Directory.CreateDirectory(SessionDir);
            HoldLiveLock();
            var file = Path.Combine(SessionDir, SafeFileName(doc.Id));
            var tmp  = file + ".tmp";
            // rebaseDirectory: false — an autosave is not a save. The destination is this
            // session's scratch folder, and rebasing the LIVE model onto it would repoint every
            // relative reference in an unsaved schematic at a directory that holds nothing but
            // recovery .csch files (and is deleted on clean exit).
            SchematicPersistence.SaveToFile(tmp, doc.ViewModel.EditModel, doc.Id,
                                            rebaseDirectory: false);
            File.Move(tmp, file, overwrite: true);
        }
        catch { /* autosave is non-critical — editing must never be interrupted */ }
    }

    // ── Clear ─────────────────────────────────────────────────────────────────

    /// <summary>Removes the recovery file for a document that was cleanly saved.</summary>
    public void ClearDoc(SchematicDocument doc)
    {
        try
        {
            var file = Path.Combine(SessionDir, SafeFileName(doc.Id));
            if (File.Exists(file)) File.Delete(file);
            PruneEmptySessionDir();
        }
        catch { }
    }

    /// <summary>Removes the entire session recovery directory on clean exit.</summary>
    public void ClearSession()
    {
        lock (LiveSessionDirs) LiveSessionDirs.Remove(SessionDir);
        ReleaseLiveLock();
        try
        {
            if (Directory.Exists(SessionDir))
                Directory.Delete(SessionDir, recursive: true);
        }
        catch { }
    }

    // ── Discovery ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns paths of prior-session recovery dirs (any session directory under the
    /// recovery root that is NOT this session's dir and contains at least one .csch file).
    /// Called at launch to find ungraceful-exit remnants.
    /// </summary>
    public static IReadOnlyList<string> FindPriorSessions(string currentSessionDir)
    {
        var result = new List<string>();
        if (!Directory.Exists(RecoveryRoot)) return result;

        try
        {
            foreach (var dir in Directory.GetDirectories(RecoveryRoot))
            {
                if (string.Equals(dir, currentSessionDir, StringComparison.OrdinalIgnoreCase))
                    continue;
                // Nor any OTHER session still live in this process. Two workspace windows are two
                // managers, and the second one's launch scan would otherwise read the first one's
                // autosaves as an ungraceful exit and offer to restore work that is open on screen.
                lock (LiveSessionDirs) { if (LiveSessionDirs.Contains(dir)) continue; }
                // Nor one a RUNNING circuitRF in another process holds: an installed copy and a
                // development build share this folder, and each launch of one offered the other's
                // open work, which Restore or Discard deleted and its next autosave wrote again.
                if (IsHeldByAnotherProcess(dir)) continue;
                if (Directory.GetFiles(dir, "*.csch").Length > 0)
                    result.Add(dir);
            }
        }
        catch { }

        return result;
    }

    /// <summary>
    /// Loads all .csch files from <paramref name="sessionDir"/> as (displayName, model) pairs.
    /// Skips corrupt files silently.
    /// </summary>
    public static IReadOnlyList<(string Name, SchematicEditModel Model)> LoadSession(
        string sessionDir)
    {
        var result = new List<(string, SchematicEditModel)>();
        if (!Directory.Exists(sessionDir)) return result;

        try
        {
            foreach (var file in Directory.GetFiles(sessionDir, "*.csch"))
            {
                try
                {
                    var (model, _, cellName) = SchematicPersistence.LoadFromFile(file);

                    // A recovered document is a SCRATCH document again — it has never been saved
                    // anywhere the user chose. LoadFromFile bases it on the file it read, which
                    // here is this recovery directory, and the caller deletes that directory
                    // immediately after restoring. Carrying it would resolve the document's
                    // relative references against a folder that no longer exists.
                    model.SchematicDirectory = null;

                    var name = !string.IsNullOrWhiteSpace(cellName)
                        ? cellName
                        : Path.GetFileNameWithoutExtension(file);
                    result.Add((name, model));
                }
                catch { /* skip corrupt or unrecognised files */ }
            }
        }
        catch { }

        return result;
    }

    /// <summary>
    /// Whether an answer to the restore offer settles it — Restore (the documents are open again) and
    /// Discard do; Later, and closing the dialog, do not. Until 2026-10 every answer deleted the prior
    /// sessions, so the button labelled Later discarded the only copy of a scratch document's work.
    /// </summary>
    public static bool AnswerSettlesOffer(Views.Dialogs.SaveChangesResult answer)
        => answer is Views.Dialogs.SaveChangesResult.Save or Views.Dialogs.SaveChangesResult.DontSave;

    /// <summary>Deletes a prior-session directory after restore or discard.</summary>
    public static void DeletePriorSession(string sessionDir)
    {
        try { Directory.Delete(sessionDir, recursive: true); }
        catch { }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    // Returns a safe filename for the doc (replaces invalid path characters with '_').
    private static string SafeFileName(string docId)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(docId.Length + 5);
        foreach (var c in docId)
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        if (sb.Length == 0) sb.Append("recovery");
        sb.Append(".csch");
        return sb.ToString();
    }

    // Removes the session dir once no document is left in it (after the last doc was saved/discarded).
    private void PruneEmptySessionDir()
    {
        if (!Directory.Exists(SessionDir)) return;
        try
        {
            if (Directory.GetFiles(SessionDir, "*.csch").Length > 0) return;
            ReleaseLiveLock();
            Directory.Delete(SessionDir, recursive: true);
        }
        catch { }
    }

    // ── Liveness across processes ─────────────────────────────────────────────
    //
    // The session holds LiveLockName open, shared, for as long as it has a folder; a probe that can open the file
    // exclusively proves no process holds it. The share-mode/flock exclusion CrashReporter's session files rely on,
    // so a session left by a crash or a kill (whose lock went with the process) is still offered.

    internal const string LiveLockName = "session.live";
    private FileStream? _liveLock;

    private void HoldLiveLock()
    {
        if (_liveLock is not null) return;
        try
        {
            _liveLock = new FileStream(Path.Combine(SessionDir, LiveLockName), FileMode.OpenOrCreate,
                                       FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        }
        catch { /* without the lock the session is merely offered by another launch, as before */ }
    }

    private void ReleaseLiveLock()
    {
        _liveLock?.Dispose();
        _liveLock = null;
    }

    /// <summary>Whether a running process holds <paramref name="sessionDir"/>'s lock.</summary>
    internal static bool IsHeldByAnotherProcess(string sessionDir)
    {
        var path = Path.Combine(sessionDir, LiveLockName);
        if (!File.Exists(path)) return false;
        try { using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
