using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TapTapCat;

public sealed class ChatMarkdown : RichTextBox
{
    private readonly Action<string> copyPath;
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(ChatMarkdown),
        new PropertyMetadata("", RefreshDocument));
    public static readonly DependencyProperty TransferPathsProperty = DependencyProperty.Register(
        nameof(TransferPaths), typeof(IReadOnlyList<string>), typeof(ChatMarkdown), new PropertyMetadata(null, RefreshDocument));

    private static readonly FontFamily CodeFont = new("Consolas");
    private static readonly Regex Fence = new(@"^ {0,3}(?<marker>`{3,}|~{3,})(?<language>.*)$");
    private static readonly Regex Heading = new(@"^ {0,3}(?<marks>#{1,6})\s+(?<body>.+)$");
    private static readonly Regex ListItem = new(@"^(?<indent>\s*)(?<marker>[-+*]|\d+[.)])\s+(?<body>.+)$");
    private static readonly Regex InlineMarkup = new(
        @"(?<code>`[^`\r\n]+`)|(?<bold>\*\*[^*\r\n]+\*\*|__[^_\r\n]+__)|(?<italic>(?<!\w)\*[^*\r\n]+\*(?!\w)|(?<!\w)_[^_\r\n]+_(?!\w))|(?<math>\$(?=\S)[^$\r\n]+(?<=\S)\$)");
    private static readonly Regex MathCommands = new(@"\\+(?<command>%|(?:times|cdot|neq?|leq?|geq?)(?![A-Za-z]))");

    public string Markdown
    {
        get => (string?)GetValue(MarkdownProperty) ?? "";
        set => SetValue(MarkdownProperty, value);
    }

    public IReadOnlyList<string>? TransferPaths
    {
        get => (IReadOnlyList<string>?)GetValue(TransferPathsProperty);
        set => SetValue(TransferPathsProperty, value);
    }

    private static void RefreshDocument(DependencyObject target, DependencyPropertyChangedEventArgs change) =>
        ((ChatMarkdown)target).Render();

    public ChatMarkdown() : this(Clipboard.SetText) { }

    internal ChatMarkdown(Action<string> copyPath)
    {
        this.copyPath = copyPath;
        IsReadOnly = true;
        IsDocumentEnabled = true;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Ink");
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }

    private void Render()
    {
        var document = new FlowDocument { PagePadding = new Thickness(0), LineHeight = 19 };
        document.SetBinding(TextElement.ForegroundProperty, new Binding(nameof(Foreground)) { Source = this });
        var paths = TransferPaths?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] lines = Markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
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
            if (paths is not null && line.StartsWith("• ", StringComparison.Ordinal) && paths.Contains(line[2..]))
            {
                string path = line[2..];
                int depth = 0;
                for (string? parent = Path.GetDirectoryName(path); parent is not null && paths.Contains(parent) && depth < 8;
                     parent = Path.GetDirectoryName(parent))
                    depth++;
                var paragraph = NewParagraph();
                paragraph.Margin = new Thickness(depth * 18, 0, 0, 2);
                paragraph.Inlines.Add(new Run("• "));
                paragraph.Inlines.Add(CreatePathLink(path));
                document.Blocks.Add(paragraph);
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

    private Hyperlink CreatePathLink(string path)
    {
        string label = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var tooltip = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
        var link = new Hyperlink(new Run(label.Length == 0 ? path : label))
        {
            Cursor = Cursors.Hand,
            Focusable = true,
            ToolTip = tooltip
        };
        link.SetResourceReference(TextElement.ForegroundProperty, "Plum");
        ToolTipService.SetInitialShowDelay(link, 300);
        AutomationProperties.SetHelpText(link, AssistantWindow.L("Скопировать полный путь", "Copy full path") + "\n" + path);
        link.Click += (_, _) =>
        {
            try
            {
                copyPath(path);
                tooltip.Text = path + "\n" + AssistantWindow.L("Путь скопирован", "Path copied");
            }
            catch (Exception error) when (error is ExternalException or UnauthorizedAccessException)
            {
                tooltip.Text = path + "\n" + AssistantWindow.L("Буфер обмена занят", "Clipboard is busy");
            }
        };
        return link;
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
