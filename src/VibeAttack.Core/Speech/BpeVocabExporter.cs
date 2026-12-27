using System.Globalization;
using System.Text;

namespace VibeAttack.Core.Speech;

/// <summary>
/// Exports a two-column plain-text <c>bpe.vocab</c> file (token + score) from a SentencePiece
/// binary <c>bpe.model</c> protobuf so <c>sherpa-onnx</c> can run BPE hotword biasing without
/// a native SentencePiece/protobuf dependency.
/// </summary>
public static class BpeVocabExporter
{
    public static bool EnsureBpeVocab(string? bpeModelPath, string bpeVocabPath)
    {
        if (string.IsNullOrWhiteSpace(bpeVocabPath))
        {
            return false;
        }

        try
        {
            if (File.Exists(bpeVocabPath) && new FileInfo(bpeVocabPath).Length > 0)
            {
                return true;
            }
        }
        catch
        {
            // Fall through to regenerate.
        }

        if (string.IsNullOrWhiteSpace(bpeModelPath) || !File.Exists(bpeModelPath))
        {
            return false;
        }

        byte[] data;
        try
        {
            data = File.ReadAllBytes(bpeModelPath);
        }
        catch
        {
            return false;
        }

        var entries = ParseSentencePiecePieces(data);
        if (entries.Count == 0)
        {
            return false;
        }

        var sb = new StringBuilder(entries.Count * 16);
        foreach (var (piece, score) in entries)
        {
            sb.Append(piece);
            sb.Append(' ');
            sb.Append(score.ToString("G9", CultureInfo.InvariantCulture));
            sb.Append('\n');
        }

        var dir = Path.GetDirectoryName(bpeVocabPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = bpeVocabPath + ".tmp";
        try
        {
            File.WriteAllText(tmpPath, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmpPath, bpeVocabPath, overwrite: true);
            return true;
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
                // Ignore temp cleanup failures.
            }

            return false;
        }
    }

    private static List<(string Piece, float Score)> ParseSentencePiecePieces(byte[] data)
    {
        var results = new List<(string Piece, float Score)>();
        var pos = 0;

        while (pos < data.Length)
        {
            if (!TryReadVarint(data, ref pos, out var tag))
            {
                break;
            }

            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 0x07);

            if (fieldNumber == 1 && wireType == 2)
            {
                if (!TryReadVarint(data, ref pos, out var lenU64) || lenU64 > int.MaxValue)
                {
                    break;
                }

                var len = (int)lenU64;
                if (pos + len > data.Length)
                {
                    break;
                }

                if (TryParseSentencePiece(data.AsSpan(pos, len), out var piece, out var score) &&
                    IsValidVocabPiece(piece))
                {
                    results.Add((piece, score));
                }

                pos += len;
            }
            else if (!SkipField(data, ref pos, wireType))
            {
                break;
            }
        }

        return results;
    }

    private static bool TryParseSentencePiece(ReadOnlySpan<byte> msg, out string piece, out float score)
    {
        piece = string.Empty;
        score = 0f;
        var hasPiece = false;
        var pos = 0;

        while (pos < msg.Length)
        {
            if (!TryReadVarint(msg, ref pos, out var tag))
            {
                return false;
            }

            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 0x07);

            if (fieldNumber == 1 && wireType == 2)
            {
                if (!TryReadVarint(msg, ref pos, out var lenU64) || lenU64 > int.MaxValue)
                {
                    return false;
                }

                var len = (int)lenU64;
                if (pos + len > msg.Length)
                {
                    return false;
                }

                piece = Encoding.UTF8.GetString(msg.Slice(pos, len));
                hasPiece = true;
                pos += len;
            }
            else if (fieldNumber == 2 && wireType == 5)
            {
                if (pos + 4 > msg.Length)
                {
                    return false;
                }

                score = BitConverter.ToSingle(msg.Slice(pos, 4));
                pos += 4;
            }
            else if (!SkipField(msg, ref pos, wireType))
            {
                return false;
            }
        }

        return hasPiece;
    }

    private static bool IsValidVocabPiece(string piece)
    {
        if (string.IsNullOrEmpty(piece))
        {
            return false;
        }

        foreach (var ch in piece)
        {
            if (ch is ' ' or '\t' or '\r' or '\n')
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        var shift = 0;

        while (pos < data.Length)
        {
            var b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return true;
            }

            shift += 7;
            if (shift >= 64)
            {
                return false;
            }
        }

        return false;
    }

    private static bool SkipField(ReadOnlySpan<byte> data, ref int pos, int wireType)
    {
        switch (wireType)
        {
            case 0: // varint
                return TryReadVarint(data, ref pos, out _);
            case 1: // 64-bit
                if (pos + 8 > data.Length) return false;
                pos += 8;
                return true;
            case 2: // length-delimited
                if (!TryReadVarint(data, ref pos, out var lenU64) || lenU64 > int.MaxValue) return false;
                var len = (int)lenU64;
                if (pos + len > data.Length) return false;
                pos += len;
                return true;
            case 5: // 32-bit
                if (pos + 4 > data.Length) return false;
                pos += 4;
                return true;
            default:
                return false;
        }
    }
}
