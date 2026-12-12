using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Interop;

/// <summary>What the clipboard held before capture, so it can be put back afterwards.</summary>
internal sealed class ClipboardSnapshot
{
    public DataObject? Data { get; init; }

    /// <summary>Formats successfully copied. Empty means the clipboard held nothing we could keep.</summary>
    public IReadOnlyList<string> Formats { get; init; } = [];

    /// <summary>False when the clipboard could not be read at all, in which case nothing is restored.</summary>
    public bool Readable { get; init; }

    /// <summary>True when the clipboard held something, but nothing this app is able to put back.</summary>
    public bool WouldBeLost { get; init; }
}

/// <summary>
/// Preserves the user's clipboard across a simulated copy.
///
/// Two rules drive the design. Everything the clipboard held is snapshotted, not just plain text,
/// so copying a spreadsheet range and then looking up a word does not silently downgrade it to
/// text. And the restore is guarded by the clipboard sequence number: if anything else wrote to
/// the clipboard after our copy, that newer content is left alone rather than being overwritten
/// with a stale snapshot.
/// </summary>
internal static class ClipboardGuard
{
    private const int RetryAttempts = 6;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(20);

    /// <summary>How long to wait for the target application to answer the copy.</summary>
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromMilliseconds(450);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(12);

    /// <summary>
    /// Formats that cannot be round-tripped through a managed <see cref="DataObject"/> and would
    /// throw or corrupt on restore. Text and the common rich formats are all kept.
    /// </summary>
    private static readonly HashSet<string> UnsupportedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "EnhancedMetafile",
        "MetaFilePict",
    };

    public static uint SequenceNumber() => GetClipboardSequenceNumber();

    /// <summary>Deep-copies the current clipboard contents. Must be called on an STA thread.</summary>
    public static ClipboardSnapshot Take()
    {
        for (var attempt = 0; attempt < RetryAttempts; attempt++)
        {
            try
            {
                var source = Clipboard.GetDataObject();
                if (source is null)
                    return new ClipboardSnapshot { Readable = true };

                var copy = new DataObject();
                var kept = new List<string>();

                var offered = source.GetFormats(autoConvert: false);

                foreach (var format in offered)
                {
                    if (UnsupportedFormats.Contains(format)) continue;

                    try
                    {
                        var data = source.GetData(format, autoConvert: false);
                        if (data is null) continue;

                        copy.SetData(format, data, autoConvert: false);
                        kept.Add(format);
                    }
                    catch (Exception)
                    {
                        // One awkward format must not cost us the rest of the clipboard.
                    }
                }

                return new ClipboardSnapshot
                {
                    Data = kept.Count > 0 ? copy : null,
                    Formats = kept,
                    Readable = true,
                    WouldBeLost = offered.Length > 0 && kept.Count == 0,
                };
            }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                // Another process holds the clipboard open. Give it a moment.
                Thread.Sleep(RetryDelay);
            }
        }

        return new ClipboardSnapshot { Readable = false };
    }

    /// <summary>
    /// Waits for the clipboard sequence number to move past <paramref name="before"/>, which is how
    /// we know the target application actually answered the copy rather than ignoring it.
    /// </summary>
    public static bool WaitForChange(uint before)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < CopyTimeout)
        {
            if (GetClipboardSequenceNumber() != before)
                return true;

            Thread.Sleep(PollInterval);
        }

        return false;
    }

    /// <summary>Reads Unicode text from the clipboard, or null when it holds none.</summary>
    public static string? ReadText()
    {
        for (var attempt = 0; attempt < RetryAttempts; attempt++)
        {
            try
            {
                return Clipboard.ContainsText(TextDataFormat.UnicodeText)
                    ? Clipboard.GetText(TextDataFormat.UnicodeText)
                    : Clipboard.ContainsText(TextDataFormat.Text)
                        ? Clipboard.GetText(TextDataFormat.Text)
                        : null;
            }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                Thread.Sleep(RetryDelay);
            }
        }

        return null;
    }

    /// <summary>
    /// Puts the snapshot back, but only when the clipboard still holds what our own copy left
    /// there. If the sequence number has moved on, something newer arrived and wins.
    /// </summary>
    public static bool Restore(ClipboardSnapshot snapshot, uint sequenceAfterOurCopy)
    {
        if (!snapshot.Readable)
            return false;

        if (GetClipboardSequenceNumber() != sequenceAfterOurCopy)
            return false; // Someone else wrote after us. Leave their content alone.

        for (var attempt = 0; attempt < RetryAttempts; attempt++)
        {
            try
            {
                if (snapshot.Data is null)
                {
                    Clipboard.Clear();
                }
                else
                {
                    // copy: true flushes the data so it outlives this process.
                    Clipboard.SetDataObject(snapshot.Data, copy: true);
                }

                return true;
            }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                Thread.Sleep(RetryDelay);
            }
        }

        return false;
    }
}
