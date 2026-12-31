using System.Text;
using System.Text.RegularExpressions;
using VibeAttack.Core.Profiles;

namespace VibeAttack.Core.Matching;

public enum MatchStatus
{
    Matched,
    NoWakePhrase,
    BelowThreshold,
    Empty
}

public sealed record MatchResult(
    MatchStatus Status,
    MacroCommand? MatchedCommand,
    string? BestCandidateName,
    double Score,
    string? WakePhraseUsed,
    string NormalizedTranscript,
    string CommandRemainder);

public sealed partial class CommandMatcher
{
    private static readonly HashSet<string> BlockedLeadingWords = new(StringComparer.Ordinal)
    {
        "stop", "dont", "quit", "halt", "wait", "not", "no"
    };

    // Ordered so multi-word and more specific replacements apply first.
    private static readonly (Regex Pattern, string Replacement)[] PhraseReplacements =
    [
        (new Regex(@"\b(?:five hundred|500)\s*(?:kilograms?|kilos?|kg)\b", RegexOptions.Compiled), "500"),
        (new Regex(@"\b(?:five hundred|500kg)\b", RegexOptions.Compiled), "500"),
        (new Regex(@"\b(?:one\s+hundred\s+(?:and\s+)?twenty|one\s+twenty|120)\s*(?:millimeters?|mm)\b", RegexOptions.Compiled), "120"),
        (new Regex(@"\b(?:one\s+hundred\s+(?:and\s+)?twenty|one\s+twenty|120mm)\b", RegexOptions.Compiled), "120"),
        (new Regex(@"\b(?:three\s+hundred\s+(?:and\s+)?eighty|three\s+eighty|380)\s*(?:millimeters?|mm)\b", RegexOptions.Compiled), "380"),
        (new Regex(@"\b(?:three\s+hundred\s+(?:and\s+)?eighty|three\s+eighty|380mm)\b", RegexOptions.Compiled), "380"),
        (new Regex(@"\b(?:one\s+hundred\s+(?:and\s+)?ten|one\s+ten|110)\s*(?:millimeters?|mm)\b", RegexOptions.Compiled), "110"),
        (new Regex(@"\b(?:one\s+hundred\s+(?:and\s+)?ten|one\s+ten|110mm)\b", RegexOptions.Compiled), "110"),
        (new Regex(@"(?:barage|berage|baridge)\b", RegexOptions.Compiled), "barrage"),
        (new Regex(@"\breinforcements?\b(?!\s+pods\b)", RegexOptions.Compiled), "reinforce"),
        (new Regex(@"\bresupplies\b", RegexOptions.Compiled), "resupply"),
        (new Regex(@"\borbital\s+napalm\s+strike\b", RegexOptions.Compiled), "orbital napalm barrage"),
        (new Regex(@"\b(?:organ|orgo)\s+(?=(?:napalm|120|380|gatling|gas|airburst|smoke|ems|walking|laser|railcannon|precision|confetti|illumination)\b)", RegexOptions.Compiled), "orbital "),
        (new Regex(@"\banti\s+materiel\b", RegexOptions.Compiled), "anti material"),
        (new Regex(@"\bcanon\b", RegexOptions.Compiled), "cannon"),
        (new Regex(@"\botto\s+cannon\b", RegexOptions.Compiled), "autocannon"),
        (new Regex(@"\bapplo\s+data\b", RegexOptions.Compiled), "upload data"),
        (new Regex(@"\be\s+m\s+s\b", RegexOptions.Compiled), "ems"),
        (new Regex(@"\bs\s+o\s+s\b", RegexOptions.Compiled), "sos"),
        (new Regex(@"\bs\s+e\s+a\s+f\b", RegexOptions.Compiled), "seaf"),
        (new Regex(@"\bf\s+r\s+v\b", RegexOptions.Compiled), "frv"),
        (new Regex(@"\bh\s+m\s+g\b", RegexOptions.Compiled), "hmg"),
        (new Regex(@"\bs\s+s\s+s\s+d\b", RegexOptions.Compiled), "sssd"),
        (new Regex(@"\b(?:c\s+four|see\s+four|c\s+4)\b", RegexOptions.Compiled), "c4"),
        (new Regex(@"\b(?:k\s+nine|canine|k\s+9)\b", RegexOptions.Compiled), "k9"),
        (new Regex(@"\bn\s+u\s+x\b", RegexOptions.Compiled), "nux"),
        (new Regex(@"\bre\s+supply\b", RegexOptions.Compiled), "resupply"),
        (new Regex(@"\bre\s+inforce\b", RegexOptions.Compiled), "reinforce"),
        (new Regex(@"\bre\s+arm\b", RegexOptions.Compiled), "rearm"),
        (new Regex(@"\bre\s+questing\b", RegexOptions.Compiled), "requesting"),
        (new Regex(@"\bexo\s+suit\b", RegexOptions.Compiled), "exosuit"),
        (new Regex(@"\bmine\s+field\b", RegexOptions.Compiled), "minefield"),
        (new Regex(@"\bair\s+burst\b", RegexOptions.Compiled), "airburst"),
        (new Regex(@"\bflyby\b", RegexOptions.Compiled), "fly by"),
        (new Regex(@"\bspear\s+gun\b", RegexOptions.Compiled), "speargun"),
        (new Regex(@"\bmaxi\s+gun\b", RegexOptions.Compiled), "maxigun"),
        (new Regex(@"\bmelta\s+gun\b", RegexOptions.Compiled), "meltagun"),
        (new Regex(@"\bmini\s+nuke\b", RegexOptions.Compiled), "mini nuke"),
        (new Regex(@"\bair\s+strike\b", RegexOptions.Compiled), "airstrike"),
        (new Regex(@"\brail\s+cannon\b", RegexOptions.Compiled), "railcannon"),
        (new Regex(@"\bauto\s+cannon\b", RegexOptions.Compiled), "autocannon"),
        (new Regex(@"\bflame\s+thrower\b", RegexOptions.Compiled), "flamethrower"),
        (new Regex(@"\bhell\s+bomb\b", RegexOptions.Compiled), "hellbomb"),
        (new Regex(@"\brail\s+gun\b", RegexOptions.Compiled), "railgun"),
    ];

    public static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        // Lowercase and replace any punctuation/non-alphanumeric characters with spaces.
        var sb = new StringBuilder(text.Length);
        var lastWasSpace = true;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        var cleaned = sb.ToString().Trim();
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        foreach (var (pattern, replacement) in PhraseReplacements)
        {
            cleaned = pattern.Replace(cleaned, replacement);
        }

        return CollapseWhitespaceRegex().Replace(cleaned, " ").Trim();
    }

    public MatchResult Match(
        string transcript,
        IReadOnlyList<string> wakePhrases,
        IReadOnlyList<MacroCommand> commands,
        double threshold)
    {
        var normalized = Normalize(transcript);
        if (string.IsNullOrEmpty(normalized))
        {
            return new MatchResult(MatchStatus.Empty, null, null, 0.0, null, string.Empty, string.Empty);
        }

        string? matchedWake = null;
        string remainder = string.Empty;

        if (wakePhrases is not null && wakePhrases.Count > 0)
        {
            var normalizedWakes = wakePhrases
                .Select(Normalize)
                .Where(w => w.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(w => w.Length)
                .ToList();

            // Prefer the longest matching wake prefix so multi-word wake phrases win.
            foreach (var rawWake in normalizedWakes)
            {
                if (normalized.Equals(rawWake, StringComparison.Ordinal))
                {
                    matchedWake = rawWake;
                    remainder = string.Empty;
                    break;
                }

                if (normalized.StartsWith(rawWake + " ", StringComparison.Ordinal))
                {
                    matchedWake = rawWake;
                    remainder = normalized[(rawWake.Length + 1)..].Trim();
                    break;
                }
            }

            // Fallback: handle BPE-split wake words ("re questing" -> "requesting"),
            // 1-char wake boundary bleed ("callings stalwart" -> "calling stalwart"),
            // and a single short (1-4 char) leading artifact token (e.g. "in calling ...", "ment requesting ...").
            if (matchedWake is null)
            {
                var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length >= 2)
                {
                    var joinedTwo = tokens[0] + tokens[1];
                    foreach (var rawWake in normalizedWakes)
                    {
                        if (joinedTwo.Equals(rawWake, StringComparison.Ordinal))
                        {
                            matchedWake = rawWake;
                            remainder = tokens.Length > 2
                                ? string.Join(' ', tokens.Skip(2))
                                : string.Empty;
                            break;
                        }
                    }
                }

                // 1-char fuzzy match on single-word wake phrases of length >= 5 (e.g. "callings" -> "calling").
                if (matchedWake is null && tokens.Length >= 2)
                {
                    foreach (var rawWake in normalizedWakes)
                    {
                        if (!rawWake.Contains(' ') && rawWake.Length >= 5 &&
                            LevenshteinDistance(tokens[0], rawWake) <= 1)
                        {
                            matchedWake = rawWake;
                            remainder = string.Join(' ', tokens.Skip(1));
                            break;
                        }
                    }
                }

                if (matchedWake is null && tokens.Length >= 3 && tokens[0].Length <= 4 &&
                    !BlockedLeadingWords.Contains(tokens[0]))
                {
                    var afterLeading = string.Join(' ', tokens.Skip(1));
                    foreach (var rawWake in normalizedWakes)
                    {
                        if (afterLeading.StartsWith(rawWake + " ", StringComparison.Ordinal))
                        {
                            matchedWake = rawWake;
                            remainder = afterLeading[(rawWake.Length + 1)..].Trim();
                            break;
                        }
                    }

                    if (matchedWake is null && tokens.Length >= 4)
                    {
                        var joinedAfterLeading = tokens[1] + tokens[2];
                        foreach (var rawWake in normalizedWakes)
                        {
                            if (joinedAfterLeading.Equals(rawWake, StringComparison.Ordinal))
                            {
                                matchedWake = rawWake;
                                remainder = string.Join(' ', tokens.Skip(3));
                                break;
                            }
                        }
                    }
                }
            }
        }

        if (matchedWake is null)
        {
            return new MatchResult(MatchStatus.NoWakePhrase, null, null, 0.0, null, normalized, string.Empty);
        }

        if (string.IsNullOrEmpty(remainder))
        {
            return new MatchResult(MatchStatus.Empty, null, null, 0.0, matchedWake, normalized, string.Empty);
        }

        if (commands is null || commands.Count == 0)
        {
            return new MatchResult(MatchStatus.BelowThreshold, null, null, 0.0, matchedWake, normalized, remainder);
        }

        var queryTokens = remainder.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        MacroCommand? bestCommand = null;
        double bestScore = -1.0;

        foreach (var command in commands)
        {
            var target = Normalize(command.Phrase);
            if (target.Length == 0)
            {
                continue;
            }

            var targetTokens = target.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var score = ScorePair(remainder, queryTokens, target, targetTokens);
            if (score > bestScore)
            {
                bestScore = score;
                bestCommand = command;
            }
        }

        if (bestCommand is null)
        {
            return new MatchResult(MatchStatus.BelowThreshold, null, null, 0.0, matchedWake, normalized, remainder);
        }

        bestScore = Math.Clamp(bestScore, 0.0, 1.0);

        // Unambiguous shortened-command fallback: if the normal score is below threshold,
        // accept when every spoken token uniquely matches a single command in the profile
        // (e.g. "orbital three eighty" -> "Orbital 380mm HE Barrage"), while rejecting
        // ambiguous fragments (e.g. "orbital strike" matching multiple orbitals).
        if (bestScore < threshold &&
            (queryTokens.Length >= 2 || (queryTokens.Length == 1 && queryTokens[0].Length >= 6)))
        {
            MacroCommand? uniqueSubset = null;
            var subsetCount = 0;

            foreach (var command in commands)
            {
                var target = Normalize(command.Phrase);
                if (target.Length == 0)
                {
                    continue;
                }

                var targetTokens = target.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (queryTokens.Length >= targetTokens.Length || HasConflictingNumbers(queryTokens, targetTokens))
                {
                    continue;
                }

                if (AllQueryTokensMatchTarget(queryTokens, targetTokens, minTokenSimilarity: 0.85))
                {
                    subsetCount++;
                    uniqueSubset = command;
                    if (subsetCount > 1)
                    {
                        break;
                    }
                }
            }

            if (subsetCount == 1 && uniqueSubset is not null)
            {
                bestCommand = uniqueSubset;
                bestScore = Math.Max(bestScore, 0.88);
            }
        }

        // Unique-number anchor fallback: when a query contains exactly one distinctive numeric token
        // (e.g. "380", "120", "500") that belongs to only ONE command in the profile, match it if at
        // least one non-numeric word also matches that command strongly (rejecting nonsense like "random 380 banana").
        if (bestScore < threshold && queryTokens.Length >= 2)
        {
            var queryNums = queryTokens.Where(t => t.Length > 0 && t.All(char.IsDigit)).ToList();
            if (queryNums.Count == 1)
            {
                var anchorNum = queryNums[0];
                MacroCommand? uniqueNumericCmd = null;
                string[]? uniqueNumericTargets = null;
                var numMatchCount = 0;

                foreach (var command in commands)
                {
                    var target = Normalize(command.Phrase);
                    if (target.Length == 0)
                    {
                        continue;
                    }

                    var targetTokens = target.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (targetTokens.Contains(anchorNum, StringComparer.Ordinal))
                    {
                        numMatchCount++;
                        uniqueNumericCmd = command;
                        uniqueNumericTargets = targetTokens;
                        if (numMatchCount > 1)
                        {
                            break;
                        }
                    }
                }

                if (numMatchCount == 1 && uniqueNumericCmd is not null && uniqueNumericTargets is not null)
                {
                    var nonNumQuery = queryTokens.Where(t => !t.All(char.IsDigit));
                    var nonNumTarget = uniqueNumericTargets.Where(t => !t.All(char.IsDigit)).ToArray();
                    var hasWordSupport = nonNumQuery.Any(qt =>
                        nonNumTarget.Any(tt => TokenSimilarity(qt, tt) >= 0.75));

                    if (hasWordSupport)
                    {
                        bestCommand = uniqueNumericCmd;
                        bestScore = Math.Max(bestScore, 0.88);
                    }
                }
            }
        }

        var status = bestScore >= threshold ? MatchStatus.Matched : MatchStatus.BelowThreshold;

        return new MatchResult(
            status,
            status == MatchStatus.Matched ? bestCommand : null,
            bestCommand.Name,
            bestScore,
            matchedWake,
            normalized,
            remainder);
    }

    private static bool AllQueryTokensMatchTarget(string[] queryTokens, string[] targetTokens, double minTokenSimilarity)
    {
        var usedTarget = new bool[targetTokens.Length];
        foreach (var qToken in queryTokens)
        {
            var matched = false;
            for (var i = 0; i < targetTokens.Length; i++)
            {
                if (usedTarget[i])
                {
                    continue;
                }

                if (TokenSimilarity(qToken, targetTokens[i]) >= minTokenSimilarity)
                {
                    usedTarget[i] = true;
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static double ScorePair(string query, string[] queryTokens, string target, string[] targetTokens)
    {
        if (query.Equals(target, StringComparison.Ordinal))
        {
            return 1.0;
        }

        var charSim = LevenshteinSimilarity(query, target);
        var tokenSim = ComputeTokenSimilarity(queryTokens, targetTokens);
        var standardScore = (0.5 * charSim) + (0.5 * tokenSim);

        if (HasConflictingNumbers(queryTokens, targetTokens))
        {
            return Math.Min(standardScore, 0.50);
        }

        // General split-word / compound-word rescue when ASR breaks a single word into pieces
        // (e.g. "stall wart" vs "stalwart", "re supply" vs "resupply").
        if (queryTokens.Length != targetTokens.Length && NumbersMatch(queryTokens, targetTokens))
        {
            var compactQuery = query.Replace(" ", "", StringComparison.Ordinal);
            var compactTarget = target.Replace(" ", "", StringComparison.Ordinal);
            if (compactQuery.Length >= 6 && compactTarget.Length >= 6)
            {
                var compactScore = compactQuery.Equals(compactTarget, StringComparison.Ordinal)
                    ? 0.99
                    : (0.75 * LevenshteinSimilarity(compactQuery, compactTarget)) + (0.25 * TokenSimilarity(compactQuery, compactTarget));

                if (compactScore >= 0.82)
                {
                    return Math.Max(standardScore, compactScore);
                }
            }
        }

        // Shifted-boundary rescue for equal-length multi-word phrases (e.g. "orbital ne pombarrage" vs "orbital napalm barrage").
        if (queryTokens.Length == targetTokens.Length && queryTokens.Length >= 3 && NumbersMatch(queryTokens, targetTokens))
        {
            var matchedTarget = new bool[targetTokens.Length];
            var unmatchedQuery = new List<string>();
            var matchedCount = 0;

            foreach (var qToken in queryTokens)
            {
                var bestIdx = -1;
                var bestSim = 0.0;
                for (var i = 0; i < targetTokens.Length; i++)
                {
                    if (matchedTarget[i]) continue;
                    var sim = TokenSimilarity(qToken, targetTokens[i]);
                    if (sim > bestSim)
                    {
                        bestSim = sim;
                        bestIdx = i;
                    }
                }

                if (bestIdx >= 0 && bestSim >= 0.85)
                {
                    matchedTarget[bestIdx] = true;
                    matchedCount++;
                }
                else
                {
                    unmatchedQuery.Add(qToken);
                }
            }

            if (unmatchedQuery.Count >= 2)
            {
                var unmatchedTarget = new List<string>(unmatchedQuery.Count);
                for (var i = 0; i < targetTokens.Length; i++)
                {
                    if (!matchedTarget[i]) unmatchedTarget.Add(targetTokens[i]);
                }

                if (unmatchedQuery.Count == unmatchedTarget.Count &&
                    unmatchedQuery.Zip(unmatchedTarget).Any(p => Math.Abs(p.First.Length - p.Second.Length) >= 2))
                {
                    var uQ = string.Concat(unmatchedQuery);
                    var uT = string.Concat(unmatchedTarget);
                    var uCharSim = LevenshteinSimilarity(uQ, uT);
                    var uPhonSim = LevenshteinSimilarity(PhoneticKey(uQ), PhoneticKey(uT));

                    if (uCharSim >= 0.72 && uPhonSim >= 0.80)
                    {
                        var unmatchedAvg = (0.5 * uCharSim) + (0.5 * uPhonSim);
                        var blendedScore = ((matchedCount * 1.0) + (unmatchedQuery.Count * unmatchedAvg)) / queryTokens.Length;
                        return Math.Max(standardScore, blendedScore);
                    }
                }
            }
        }

        return standardScore;
    }

    private static bool HasConflictingNumbers(string[] queryTokens, string[] targetTokens)
    {
        var queryNums = queryTokens.Where(t => t.Length > 0 && t.All(char.IsDigit)).ToList();
        var targetNums = targetTokens.Where(t => t.Length > 0 && t.All(char.IsDigit)).ToList();
        return queryNums.Count > 0 && targetNums.Count > 0 && !queryNums.SequenceEqual(targetNums, StringComparer.Ordinal);
    }

    private static bool NumbersMatch(string[] queryTokens, string[] targetTokens)
    {
        var queryNums = queryTokens.Where(t => t.Length > 0 && t.All(char.IsDigit)).ToList();
        var targetNums = targetTokens.Where(t => t.Length > 0 && t.All(char.IsDigit)).ToList();
        return queryNums.SequenceEqual(targetNums, StringComparer.Ordinal);
    }

    private static double ComputeTokenSimilarity(string[] queryTokens, string[] targetTokens)
    {
        if (queryTokens.Length == 0 || targetTokens.Length == 0)
        {
            return 0.0;
        }

        // Greedy best one-to-one token matching using max(Levenshtein, phonetic) similarity.
        var usedTarget = new bool[targetTokens.Length];
        double matchedSum = 0.0;

        foreach (var qToken in queryTokens)
        {
            var bestTokenScore = 0.0;
            var bestIndex = -1;

            for (var i = 0; i < targetTokens.Length; i++)
            {
                if (usedTarget[i])
                {
                    continue;
                }

                var sim = TokenSimilarity(qToken, targetTokens[i]);
                if (sim > bestTokenScore)
                {
                    bestTokenScore = sim;
                    bestIndex = i;
                }
            }

            if (bestIndex >= 0 && bestTokenScore >= 0.45)
            {
                usedTarget[bestIndex] = true;
                matchedSum += bestTokenScore;
            }
        }

        // Dividing by max token count applies a natural penalty for both extra and missing words,
        // ensuring e.g. "machine gun" does not score 1.0 against "machine gun sentry" or "heavy machine gun".
        var maxCount = Math.Max(queryTokens.Length, targetTokens.Length);
        var baseScore = matchedSum / maxCount;

        // Slight additional penalty when token counts differ so exact-length matches always win ties.
        var countDiff = Math.Abs(queryTokens.Length - targetTokens.Length);
        var lengthPenalty = countDiff > 0 ? Math.Min(0.15, countDiff * 0.05) : 0.0;

        return Math.Max(0.0, baseScore - lengthPenalty);
    }

    private static double TokenSimilarity(string a, string b)
    {
        if (a.Equals(b, StringComparison.Ordinal))
        {
            return 1.0;
        }

        var lev = LevenshteinSimilarity(a, b);
        var pa = PhoneticKey(a);
        var pb = PhoneticKey(b);
        if (pa.Length > 0 && pb.Length > 0)
        {
            if (pa.Equals(pb, StringComparison.Ordinal))
            {
                // Phonetic match gets a strong score while keeping exact spelling slightly higher.
                return Math.Max(lev, 0.90);
            }

            var pLev = LevenshteinSimilarity(pa, pb);
            return Math.Max(lev, pLev * 0.88);
        }

        return lev;
    }

    private static double LevenshteinSimilarity(string a, string b)
    {
        var maxLen = Math.Max(a.Length, b.Length);
        if (maxLen == 0)
        {
            return 1.0;
        }

        var distance = LevenshteinDistance(a, b);
        return 1.0 - ((double)distance / maxLen);
    }

    private static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];

        for (var j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            var ca = a[i - 1];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = ca == b[j - 1] ? 0 : 1;
                var del = prev[j] + 1;
                var ins = curr[j - 1] + 1;
                var sub = prev[j - 1] + cost;
                curr[j] = Math.Min(Math.Min(del, ins), sub);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }

    private static string PhoneticKey(string token)
    {
        if (token.Length == 0)
        {
            return string.Empty;
        }

        // Preserve pure numeric tokens exactly so "120" never matches "380".
        if (token.All(char.IsDigit))
        {
            return token;
        }

        var normalized = token
            .Replace("ph", "f", StringComparison.Ordinal)
            .Replace("ck", "k", StringComparison.Ordinal)
            .Replace("qu", "k", StringComparison.Ordinal)
            .Replace("wh", "w", StringComparison.Ordinal)
            .Replace("wr", "r", StringComparison.Ordinal)
            .Replace("kn", "n", StringComparison.Ordinal)
            .Replace('c', 'k')
            .Replace('q', 'k')
            .Replace('z', 's')
            .Replace('y', 'i');

        // Fold leading vowel clusters ("au"/"aw") and any leading vowel to 'a' so ASR
        // vowel swaps like "auto" <-> "otto" and "upload" <-> "applo" match cleanly.
        if (normalized.StartsWith("au", StringComparison.Ordinal) ||
            normalized.StartsWith("aw", StringComparison.Ordinal))
        {
            normalized = "a" + normalized[2..];
        }
        else if (normalized[0] is 'a' or 'e' or 'i' or 'o' or 'u')
        {
            normalized = "a" + normalized[1..];
        }

        var sb = new StringBuilder(normalized.Length);
        char last = '\0';
        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (ch == last)
            {
                continue;
            }

            // Keep the leading character; drop interior vowels for rough consonant skeleton.
            if (i > 0 && ch is 'a' or 'e' or 'i' or 'o' or 'u')
            {
                last = ch;
                continue;
            }

            sb.Append(ch);
            last = ch;
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWhitespaceRegex();
}
