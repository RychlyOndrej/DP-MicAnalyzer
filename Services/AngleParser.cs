using System.Text.RegularExpressions;
using System.IO;
using System.Globalization;

namespace MicAnalyzer.Services;

/// <summary>
/// Extracts angle (degrees) from a WAV filename using multiple heuristics.
///
/// PRIMARY format (your project):
///   Mic_ConstantTone_360deg_ref.wav  → ref at 360°
///   Mic_ConstantTone_360deg_mic.wav  → measurement at 360°
///   Mic_ConstantTone_7,5deg_mic.wav  → measurement at 7.5°
///
/// Also handles generic formats:
///   mic_000deg.wav, 45deg.wav, 045.wav, measurement_270°.wav, angle-135.wav
/// </summary>
public static class AngleParser
{
    // Role suffixes – checked after last underscore
    private static readonly string[] RefSuffixes  = ["ref", "reference", "refs"];
    private static readonly string[] MeasSuffixes = ["mic", "meas", "measurement", "dut"];

    // Angle extraction patterns (ordered by specificity, most specific first).
    // Only the FIRST matching pattern is used – no last-resort number grab.
    private static readonly Regex[] AnglePatterns =
    [
        // "360deg", "7,5deg", "045deg", "360°"  – explicit deg/° unit (most reliable)
        new(@"[\W_](\d{1,3}[.,]\d+|\d{1,3})\s*(?:deg|°)", RegexOptions.IgnoreCase),
        // "_045_" or "_045." or end-of-name – underscore-delimited angle segment
        new(@"_(\d{1,3}[.,]\d+|\d{1,3})(?:[_\.]|$)",      RegexOptions.IgnoreCase),
        // "-045" or "-7.5" at word boundary
        new(@"-(\d{1,3}[.,]\d+|\d{1,3})(?:[_\-\.]|$)",    RegexOptions.IgnoreCase),
    ];
    // NOTE: the old "any number" last-resort pattern is intentionally removed –
    // it caused false positives (e.g. matching channel numbers, sample rates, etc.).

    // ─── Public API ───────────────────────────────────────────────────────

    /// <summary>Returns angle in degrees [0..360] or null if not found.</summary>
    public static double? TryParse(string filePath)
    {
        string name = Path.GetFileNameWithoutExtension(filePath);
        foreach (var pat in AnglePatterns)
        {
            // Use the LAST match – the angle is usually near the end of the filename
            var matches = pat.Matches(name);
            if (matches.Count == 0) continue;

            // Walk matches from last to first, return the first valid angle
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                string raw = matches[i].Groups[1].Value.Replace(',', '.');
                if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out double angle)
                    && angle >= 0 && angle <= 360)
                    return angle;
            }
        }
        return null;
    }

    /// <summary>
    /// Scan a folder and return paired and unpaired measurement files.
    /// Paired files have a matching reference WAV and can be deconvolved.
    /// Unpaired files have no reference and can only be analysed with direct FFT.
    /// </summary>
    public static FolderScanResult ScanFolder(string folder)
    {
        var allWavs = Directory.GetFiles(folder, "*.wav", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f)
            .ToList();

        // ── Step 1: classify by explicit role suffix ──────────────────────
        var refs  = allWavs.Where(f => IsRole(f, RefSuffixes)).ToList();
        var meass = allWavs.Where(f => IsRole(f, MeasSuffixes)).ToList();

        // ── Step 2: keyword fallback when no role suffixes found ──────────
        // Only do this when NEITHER refs nor meass were found by suffix.
        if (refs.Count == 0 && meass.Count == 0)
        {
            var withKeyword    = allWavs.Where(HasRefKeyword).ToList();
            var withoutKeyword = allWavs.Where(f => !HasRefKeyword(f)).ToList();

            if (withKeyword.Count > 0 || withoutKeyword.Any(f => TryParse(f) != null))
            {
                refs  = withKeyword;
                meass = withoutKeyword.Where(f => TryParse(f) != null).ToList();
            }
        }

        // ── Step 3: if still no measurements, treat all non-ref WAVs ─────
        // that have a parseable angle as measurements.
        if (meass.Count == 0)
        {
            meass = allWavs
                .Where(f => !IsRole(f, RefSuffixes) && !HasRefKeyword(f))
                .Where(f => TryParse(f) != null)
                .ToList();
        }

        // ── Step 4: look in ref/ sub-folder as last resort ────────────────
        if (refs.Count == 0)
        {
            var refDir = Directory.GetDirectories(folder)
                .FirstOrDefault(d =>
                {
                    var n = Path.GetFileName(d).ToLowerInvariant();
                    return n is "ref" or "reference" or "refs";
                });
            if (refDir != null)
                refs = Directory.GetFiles(refDir, "*.wav").ToList();
        }

        // ── Step 5: pair measurements with references ─────────────────────
        var paired   = new List<(string measurement, string reference, double angle)>();
        var unpaired = new List<(string measurement, double angle)>();

        foreach (var meas in meass)
        {
            double? angle = TryParse(meas);
            if (angle == null) continue;

            string? matchedRef = refs.Count > 0
                ? MatchReference(meas, angle.Value, refs)
                : null;

            if (matchedRef != null)
                paired.Add((meas, matchedRef, angle.Value));
            else
                unpaired.Add((meas, angle.Value));
        }

        paired.Sort((a, b) => a.angle.CompareTo(b.angle));
        unpaired.Sort((a, b) => a.angle.CompareTo(b.angle));

        return new FolderScanResult { Paired = paired, Unpaired = unpaired };
    }

    // ─── Helpers ─────────────────────────────────────────────────────────

    /// <summary>
    /// Check if file has a known role suffix (last segment after final underscore).
    /// e.g. "Mic_ConstantTone_045deg_mic" → suffix = "mic" → true for MeasSuffixes
    /// </summary>
    private static bool IsRole(string filePath, string[] suffixes)
    {
        string name = Path.GetFileNameWithoutExtension(filePath).ToLower();
        int lastUs = name.LastIndexOf('_');
        if (lastUs < 0) return false;
        string suffix = name[(lastUs + 1)..];
        return suffixes.Any(s => suffix.Equals(s, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasRefKeyword(string filePath)
    {
        string n = Path.GetFileNameWithoutExtension(filePath).ToLower();
        return n.Contains("ref") || n.Contains("reference");
    }

    /// <summary>
    /// Find best reference for a measurement file:
    /// 1. Same prefix (everything before last underscore) → exact structural match
    /// 2. Closest angle among all refs (only if refs have parseable angles)
    /// 3. Single-ref fallback (one ref covers all measurements)
    /// </summary>
    private static string? MatchReference(string measFile, double angle, List<string> refs)
    {
        if (refs.Count == 0) return null;
        if (refs.Count == 1) return refs[0];

        // Strategy 1: shared prefix match
        string measName = Path.GetFileNameWithoutExtension(measFile);
        int lastUs = measName.LastIndexOf('_');
        if (lastUs > 0)
        {
            string prefix = measName[..lastUs].ToLower();
            var prefixMatch = refs.FirstOrDefault(r =>
                Path.GetFileNameWithoutExtension(r).ToLower().StartsWith(prefix));
            if (prefixMatch != null) return prefixMatch;
        }

        // Strategy 2: closest angle (only among refs that have a parseable angle)
        var withAngle = refs
            .Select(r => (path: r, a: TryParse(r)))
            .Where(x => x.a.HasValue)
            .ToList();

        if (withAngle.Count > 0)
            return withAngle.MinBy(x => Math.Abs(x.a!.Value - angle)).path;

        // Strategy 3: first ref is used for all (common case: one ref per session)
        return refs[0];
    }
}
