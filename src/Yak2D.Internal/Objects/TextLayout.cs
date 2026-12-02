using System;

namespace Yak2D.Internal
{
    public static class TextLayout
    {
        //The character itself, else '?', else null (skip the character with no advance)
        public static FontCharacter ResolveCharacter(SubFont font, char ch)
        {
            if (font.Characters.TryGetValue(ch, out var chr))
            {
                return chr;
            }

            if (font.Characters.TryGetValue('?', out var fallback))
            {
                return fallback;
            }

            return null;
        }

        //Unscaled kerning amount (BMFont 'amount') to add to the pen before drawing 'current'
        public static float KerningAmount(SubFont font, char previous, char current)
        {
            if (!font.HasKernings || font.Kernings == null)
            {
                return 0.0f;
            }

            if (font.Kernings.TryGetValue(previous, out var pairs) && pairs.TryGetValue(current, out var amount))
            {
                return amount;
            }

            return 0.0f;
        }

        //Width of the widest line, laid out with the same rules as DrawString
        public static float MeasureStringLength(SubFont font, string text, float fontSize, bool useKernings)
        {
            var scalar = fontSize / font.Size;

            var widest = 0.0f;
            var line = 0.0f;

            for (var c = 0; c < text.Length; c++)
            {
                var ch = text[c];

                switch (ch)
                {
                    case '\n':
                        widest = Math.Max(widest, line);
                        line = 0.0f;
                        continue;
                    case '\t':
                        line += fontSize;
                        continue;
                }

                var chr = ResolveCharacter(font, ch);
                if (chr == null)
                {
                    continue;
                }

                if (useKernings && c != 0)
                {
                    line += scalar * KerningAmount(font, text[c - 1], ch);
                }

                line += scalar * chr.XAdvance;
            }

            return Math.Max(widest, line);
        }
    }
}
