using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace TapTapCat;

public sealed class ChatMarkdown : RichTextBox
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(ChatMarkdown),
        new PropertyMetadata("", (target, change) => ((ChatMarkdown)target).Render((string?)change.NewValue ?? "")));

    private static readonly FontFamily CodeFont = new("Consolas");
    private static readonly Regex Fence = new(@"^ {0,3}(?<marker>`{3,}|~{3,})(?<language>.*)$");
    private static readonly Regex Heading = new(@"^ {0,3}(?<marks>#{1,6})\s+(?<body>.+)$");
    private static readonly Regex ListItem = new(@"^(?<indent>\s*)(?<marker>[-+*]|\d+[.)])\s+(?<body>.+)$");
    private static readonly Regex InlineMarkup = new(
        @"(?<code>`[^`\r\n]+`)|(?<bold>\*\*[^*\r\n]+\*\*|__[^_\r\n]+__)|(?<italic>(?<!\w)\*[^*\r\n]+\*(?!\w)|(?<!\w)_[^_\r\n]+_(?!\w))|(?<math>\$(?=\S)[^$\r\n]+(?<=\S)\$)");
    private static readonly Regex MathCommands = new(@"\\+(?<command>%|(?:times|cdot|neq?|leq?|geq?)(?![A-Za-z]))");

    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public ChatMarkdown()
    {
        IsReadOnly = true;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Ink");
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }

    private void Render(string markdown)
    {
        var document = new FlowDocument { PagePadding = new Thickness(0), LineHeight = 19 };
        document.SetBinding(TextElement.ForegroundProperty, new Binding(nameof(Foreground)) { Source = this });
        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        Paragraph? prose = null;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            var fence = Fence.Match(line);
            if (fence.Success)
            {
                prose = null;
                string marker = fence.Groups["marker"].Value;
                var code = NewParagraph();
                code.Padding = new Thickness(8, 5, 8, 5);
                code.FontFamily = CodeFont;
                code.SetResourceReference(TextElement.BackgroundProperty, "Shelf");
                while (++i < lines.Length)
                {
                    if (lines[i].TrimStart(' ').StartsWith(marker, StringComparison.Ordinal) &&
                        lines[i].Trim().All(character => character == marker[0]))
                        break;
                    if (code.Inlines.Count != 0)
                        code.Inlines.Add(new LineBreak());
                    code.Inlines.Add(new Run(lines[i]));
                }
                document.Blocks.Add(code);
                continue;
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                prose = null;
                continue;
            }
            var heading = Heading.Match(line);
            var item = ListItem.Match(line);
            if (heading.Success || item.Success)
            {
                prose = null;
                var paragraph = NewParagraph();
                if (heading.Success)
                {
                    paragraph.FontWeight = FontWeights.SemiBold;
                    paragraph.FontSize = heading.Groups["marks"].Length < 3 ? 17 : 15;
                    AddInlines(paragraph, heading.Groups["body"].Value);
                }
                else
                {
                    string marker = item.Groups["marker"].Value;
                    paragraph.Margin = new Thickness(12 + Math.Min(30, item.Groups["indent"].Length * 4), 0, 0, 3);
                    paragraph.Inlines.Add(new Run(marker.Length == 1 ? "•  " : marker + "  "));
                    AddInlines(paragraph, item.Groups["body"].Value);
                }
                document.Blocks.Add(paragraph);
                continue;
            }
            if (prose is null)
            {
                prose = NewParagraph();
                document.Blocks.Add(prose);
            }
            else
                prose.Inlines.Add(new LineBreak());
            AddInlines(prose, line);
        }
        if (document.Blocks.LastBlock is Paragraph last)
            last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
        Document = document;
    }

    private static Paragraph NewParagraph() => new() { Margin = new Thickness(0, 0, 0, 8) };

    private static void AddInlines(Paragraph paragraph, string text)
    {
        int position = 0;
        foreach (Match match in InlineMarkup.Matches(text))
        {
            if (match.Index > position)
                paragraph.Inlines.Add(new Run(FormatMath(text[position..match.Index])));
            string value = match.Value;
            if (match.Groups["code"].Success)
            {
                var code = new Run(value[1..^1]) { FontFamily = CodeFont };
                code.SetResourceReference(TextElement.BackgroundProperty, "Shelf");
                paragraph.Inlines.Add(code);
            }
            else if (match.Groups["bold"].Success)
                paragraph.Inlines.Add(new Bold(new Run(FormatMath(value[2..^2]))));
            else if (match.Groups["italic"].Success)
                paragraph.Inlines.Add(new Italic(new Run(FormatMath(value[1..^1]))));
            else
                paragraph.Inlines.Add(new Run(FormatMath(value[1..^1])));
            position = match.Index + match.Length;
        }
        if (position < text.Length)
            paragraph.Inlines.Add(new Run(FormatMath(text[position..])));
    }

    private static string FormatMath(string text) => MathCommands.Replace(text, match => match.Groups["command"].Value switch
    {
        "times" => "×",
        "cdot" => "·",
        "neq" or "ne" => "≠",
        "leq" or "le" => "≤",
        "geq" or "ge" => "≥",
        _ => "%"
    });
}
