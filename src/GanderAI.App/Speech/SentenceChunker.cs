using System.Text;

namespace GanderAI.App.Speech;

/// <summary>
/// Cuts streamed text into sentences as it arrives, so each can be spoken as soon as it is
/// complete rather than waiting for the whole answer.
/// </summary>
/// <remarks>
/// A sentence ends at ".", "!" or "?" followed by whitespace, or at a line break, which is how
/// numbered steps arrive. Not at a decimal ("3.5"), a version or file name ("v1.0",
/// "setup.exe"), a web address ("example.com/page") - none of those are followed by
/// whitespace - nor after a common abbreviation ("e.g.", "Dr.") or a step number at the start
/// of a line ("1. Open the menu"). A terminator at the very end of the text so far is held
/// until the next character shows whether it really ends the sentence.
/// </remarks>
internal sealed class SentenceChunker
{
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "e.g", "i.e", "etc", "vs", "mr", "mrs", "ms", "dr", "st", "no", "approx", "fig", "ca",
    };

    private readonly StringBuilder _buffer = new();

    /// <summary>Adds streamed text and returns the sentences it completed, in order.</summary>
    internal IReadOnlyList<string> Append(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        _buffer.Append(text);
        List<string> sentences = [];
        int start = 0;
        string buffer = _buffer.ToString();

        for (int i = 0; i < buffer.Length; i++)
        {
            char c = buffer[i];
            int end;

            if (c == '\n')
            {
                end = i;
            }
            else if (c is '.' or '!' or '?')
            {
                // Closing quotes and brackets belong to the sentence they close.
                int after = i + 1;
                while (after < buffer.Length && buffer[after] is '"' or '\'' or ')' or '”' or '’')
                {
                    after++;
                }

                if (after >= buffer.Length)
                {
                    // Cannot tell yet whether this ends the sentence.
                    break;
                }

                if (!char.IsWhiteSpace(buffer[after]) || (c == '.' && IsNotASentenceEnd(buffer, start, i)))
                {
                    continue;
                }

                end = after;
                i = after - 1;
            }
            else
            {
                continue;
            }

            AddSentence(sentences, buffer[start..end]);
            start = end;
        }

        _buffer.Clear().Append(buffer[start..]);
        return sentences;
    }

    /// <summary>The text after the last complete sentence, at the end of the stream.</summary>
    internal string Flush()
    {
        string rest = _buffer.ToString().Trim();
        _buffer.Clear();
        return rest;
    }

    private static void AddSentence(List<string> sentences, string candidate)
    {
        string sentence = candidate.Trim();
        if (sentence.Length > 0)
        {
            sentences.Add(sentence);
        }
    }

    /// <summary>A full stop after an abbreviation, a lone initial, or a step number.</summary>
    private static bool IsNotASentenceEnd(string buffer, int sentenceStart, int dot)
    {
        int wordStart = dot;
        while (wordStart > sentenceStart && !char.IsWhiteSpace(buffer[wordStart - 1]))
        {
            wordStart--;
        }

        string word = buffer[wordStart..dot].TrimStart('(', '"', '\'');
        if (word.Length == 0)
        {
            return false;
        }

        if (Abbreviations.Contains(word))
        {
            return true;
        }

        // "1." or "12." as the first thing on a line is a step number, not a sentence.
        bool startsLine = buffer[sentenceStart..wordStart].Trim().Length == 0;
        return startsLine && word.All(char.IsDigit);
    }
}
