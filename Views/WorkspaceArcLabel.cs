using System.Globalization;

namespace AIUsageMonitor.Views;

internal sealed class WorkspaceArcLabel(float midpoint, bool upper, bool numeric) : Grid
{
    private string? _text;
    private Color? _color;

    public void Update(string text, Color color)
    {
        if (_text == text)
        {
            if (!Equals(_color, color))
            {
                foreach (Label letter in Children)
                    letter.TextColor = color;
                _color = color;
            }
            return;
        }

        _text = text;
        _color = color;
        InputTransparent = true;

        var glyphs = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
            glyphs.Add(enumerator.GetTextElement());

        const float radius = 41f;
        const float maxSpan = 53f;
        float fontSize = numeric ? 13 : 11;
        var widths = glyphs.Select(glyph => Advance(glyph, fontSize)).ToArray();
        float textWidth = widths.Sum();
        float maxWidth = radius * maxSpan * MathF.PI / 180;
        if (textWidth > maxWidth)
        {
            float scale = maxWidth / textWidth;
            fontSize *= scale;
            for (int i = 0; i < widths.Length; i++)
                widths[i] *= scale;
            textWidth = maxWidth;
        }

        float offset = -textWidth / 2;
        int letterIndex = 0;
        for (int i = 0; i < glyphs.Count; i++)
        {
            string glyph = glyphs[i];
            float width = widths[i];
            float angularOffset = (offset + width / 2) / radius * 180 / MathF.PI;
            offset += width;
            if (string.IsNullOrWhiteSpace(glyph))
                continue;

            float angle = midpoint + (upper ? angularOffset : -angularOffset);
            float radians = angle * MathF.PI / 180;
            var letter = letterIndex < Children.Count ? (Label)Children[letterIndex] : AddLetter();
            letterIndex++;
            letter.Text = glyph;
            letter.FontSize = fontSize;
            letter.TextColor = color;
            letter.TranslationX = radius * MathF.Cos(radians);
            letter.TranslationY = radius * MathF.Sin(radians);
            letter.Rotation = upper ? angle - 270 : angle - 90;
            letter.IsVisible = true;
        }
        for (int i = letterIndex; i < Children.Count; i++)
            ((Label)Children[i]).IsVisible = false;
    }

    private Label AddLetter()
    {
        var letter = new Label
        {
            FontFamily = "Segoe UI",
            FontAttributes = numeric ? FontAttributes.Bold : FontAttributes.None,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            WidthRequest = 22,
            HeightRequest = 22,
            InputTransparent = true
        };
        AutomationProperties.SetIsInAccessibleTree(letter, false);
        Children.Add(letter);
        return letter;
    }

    private static float Advance(string glyph, float fontSize)
    {
        char c = glyph[0];
        float em = c switch
        {
            ' ' => .34f,
            'i' or 'l' or 'I' or '1' or '.' or ',' => .39f,
            'm' or 'M' or 'w' or 'W' or '%' => .85f,
            >= '\u2e80' => 1.0f,
            _ when char.IsUpper(c) => .68f,
            _ when char.IsDigit(c) => .62f,
            _ => .58f
        };
        return fontSize * em + .35f;
    }
}
