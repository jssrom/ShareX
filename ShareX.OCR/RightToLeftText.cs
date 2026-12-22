#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using System.Globalization;
using System.Text;

namespace ShareX.OCR;

// The recognition model reads a line image from left to right, so text in a right-to-left script such as Arabic or
// Hebrew comes out in the order it is drawn, last letter first. This puts it back in reading order, as PaddleOCR does
// for its Arabic models: the right-to-left parts of a line are reversed, while Latin words and numbers inside them
// keep their own left-to-right order.
internal static class RightToLeftText
{
    private enum CharType
    {
        Neutral,
        LeftToRight,
        RightToLeft,
        Number
    }

    // A single one of these between two digits belongs to the number, as in 3.5, 1,000, 10:30 or 2026/12/22.
    private const string NumberSeparators = ".,:/\u060C\u066B\u066C";

    // These also belong to a number between two digits, as in 3-5, and these signs belong to the number they touch, as
    // in 50% or 30°, but only where the number is not written in Arabic text. After an Arabic word, 50% is drawn as %50
    // and 3-5 as 5-3, as the Unicode bidirectional algorithm lays them out.
    private const string LatinNumberSeparators = "-+";
    private const string NumberSigns = "%\u066A\u2030\u00B0$\u20AC\u00A3\u00A5#";

    private const string MirroredPairs = "()[]{}<>\u00AB\u00BB";

    public static bool IsRightToLeft(string text)
    {
        int rightToLeft = 0, leftToRight = 0;

        foreach (char c in text)
        {
            CharType type = GetCharType(c);

            if (type == CharType.RightToLeft)
            {
                rightToLeft++;
            }
            else if (type == CharType.LeftToRight)
            {
                leftToRight++;
            }
        }

        return rightToLeft > leftToRight;
    }

    // Takes text as the model read it, left to right across the image, and returns it in reading order.
    public static string ToReadingOrder(string text)
    {
        CharType[] types = [.. text.Select(GetCharType)];

        if (!types.Contains(CharType.RightToLeft))
        {
            return text;
        }

        if (IsRightToLeft(text))
        {
            return Reverse(text, types);
        }

        // A mostly left-to-right line keeps its order, and only each right-to-left part of it is reversed. A part runs
        // from one right-to-left letter to the last one that follows it before a left-to-right letter.
        StringBuilder result = new();
        int i = 0;

        while (i < text.Length)
        {
            if (types[i] != CharType.RightToLeft)
            {
                result.Append(text[i++]);
                continue;
            }

            int end = i;

            for (int j = i; j < text.Length && types[j] != CharType.LeftToRight; j++)
            {
                if (types[j] == CharType.RightToLeft)
                {
                    end = j;
                }
            }

            result.Append(Reverse(text[i..(end + 1)], types[i..(end + 1)]));
            i = end + 1;
        }

        return result.ToString();
    }

    // Reverses a right-to-left line drawn from left to right. Runs of left-to-right text and numbers stay as they are
    // and change places with the rest, which is reversed letter by letter, with brackets turned to face the other way.
    private static string Reverse(string text, CharType[] types)
    {
        types = ResolveNumbers(text, types);
        List<string> parts = [];
        int i = 0;

        while (i < text.Length)
        {
            CharType type = types[i];
            int start = i;

            if (type is CharType.LeftToRight or CharType.Number)
            {
                while (i < text.Length && types[i] == type)
                {
                    i++;
                }

                parts.Add(text[start..i]);
            }
            else
            {
                parts.Add(Mirror(text[i++]).ToString());
            }
        }

        parts.Reverse();
        return string.Concat(parts);
    }

    private static CharType[] ResolveNumbers(string text, CharType[] types)
    {
        CharType[] resolved = [.. types];
        bool[] arabic = GetArabicNumbers(text, types);

        // Separators and signs that are part of a number.
        for (int i = 0; i < text.Length; i++)
        {
            if (resolved[i] == CharType.Neutral && i > 0 && i < text.Length - 1 && types[i - 1] == CharType.Number && types[i + 1] == CharType.Number &&
                (NumberSeparators.Contains(text[i]) || (!arabic[i - 1] && LatinNumberSeparators.Contains(text[i]))))
            {
                resolved[i] = CharType.Number;
            }
        }

        for (int i = 0; i < text.Length; i++)
        {
            if (resolved[i] == CharType.Neutral && NumberSigns.Contains(text[i]) &&
                (TouchesNumber(text, resolved, arabic, i, -1) || TouchesNumber(text, resolved, arabic, i, 1)))
            {
                resolved[i] = CharType.Number;
            }
        }

        // A number that follows left-to-right text belongs to it, as in "Windows 11".
        CharType lastStrong = CharType.Neutral;

        for (int i = 0; i < text.Length; i++)
        {
            if (resolved[i] == CharType.Number && lastStrong == CharType.LeftToRight)
            {
                resolved[i] = CharType.LeftToRight;
            }
            else if (resolved[i] is CharType.LeftToRight or CharType.RightToLeft)
            {
                lastStrong = resolved[i];
            }
        }

        // Spaces and punctuation between two left-to-right words belong to them, as in "Hello World".
        for (int i = 0; i < text.Length; i++)
        {
            if (resolved[i] != CharType.Neutral)
            {
                continue;
            }

            int end = i;

            while (end < text.Length && resolved[end] == CharType.Neutral)
            {
                end++;
            }

            if (i > 0 && end < text.Length && resolved[i - 1] == CharType.LeftToRight && resolved[end] == CharType.LeftToRight)
            {
                Array.Fill(resolved, CharType.LeftToRight, i, end - i);
            }

            i = end - 1;
        }

        return resolved;
    }

    // Marks the digits of numbers written in Arabic text: those in Arabic-Indic digits, and those whose nearest letter
    // before them in reading order, which is the nearest one to their right in the line image, is Arabic.
    private static bool[] GetArabicNumbers(string text, CharType[] types)
    {
        bool[] arabic = new bool[text.Length];
        bool arabicContext = false;

        for (int i = text.Length - 1; i >= 0; i--)
        {
            if (types[i] == CharType.LeftToRight)
            {
                arabicContext = false;
            }
            else if (types[i] == CharType.RightToLeft)
            {
                arabicContext = IsArabicLetter(text[i]);
            }
            else if (char.IsDigit(text[i]))
            {
                arabic[i] = arabicContext || text[i] is (>= '\u0660' and <= '\u0669');
            }
        }

        return arabic;
    }

    // Arabic, Syriac and Thaana letters, which the Unicode bidirectional algorithm treats differently from Hebrew ones.
    private static bool IsArabicLetter(char c)
    {
        return c is (>= '\u0600' and <= '\u07BF') or (>= '\u0860' and <= '\u08FF') or (>= '\uFB50' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFF');
    }

    // Whether the sign at index, and any signs next to it in direction, end at a digit of a number not written in
    // Arabic text.
    private static bool TouchesNumber(string text, CharType[] types, bool[] arabic, int index, int direction)
    {
        for (int i = index + direction; i >= 0 && i < text.Length; i += direction)
        {
            if (types[i] == CharType.Number && char.IsDigit(text[i]))
            {
                return !arabic[i];
            }

            if (!NumberSigns.Contains(text[i]))
            {
                return false;
            }
        }

        return false;
    }

    private static char Mirror(char c)
    {
        int index = MirroredPairs.IndexOf(c);
        return index < 0 ? c : MirroredPairs[index ^ 1];
    }

    private static CharType GetCharType(char c)
    {
        // Digits, Arabic-Indic ones included, are written left to right in every script.
        if (char.IsDigit(c))
        {
            return CharType.Number;
        }

        // The Arabic comma, percent sign and decimal and thousands separators can be part of a number.
        if (c is '\u060C' or (>= '\u066A' and <= '\u066C'))
        {
            return CharType.Neutral;
        }

        // Hebrew, Arabic, Syriac, Thaana, N'Ko and the Arabic presentation forms.
        if (c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFF'))
        {
            return CharType.RightToLeft;
        }

        return char.IsLetter(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? CharType.LeftToRight : CharType.Neutral;
    }
}
