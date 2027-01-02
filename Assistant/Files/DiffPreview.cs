using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace TapTapCat;

public sealed class DiffPreview : RichTextBox
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(DiffPreview), new PropertyMetadata("", OnTextChanged));

    public DiffPreview()
    {
        IsReadOnly = true;
        BorderThickness = new Thickness(0);
        FontFamily = new FontFamily("Consolas");
        FontSize = 12;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
    }

    public string Text
    {
        get => (string?)GetValue(TextProperty) ?? "";
        set => SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var view = (DiffPreview)target;
        var document = new FlowDocument { PagePadding = new Thickness(4), LineHeight = 18 };
        document.SetBinding(TextElement.ForegroundProperty, new Binding(nameof(Foreground)) { Source = view });
        foreach (string line in view.Text.Split('\n'))
        {
            string value = line.TrimEnd('\r');
            var paragraph = new Paragraph(new Run(value)) { Margin = new Thickness(0), Padding = new Thickness(4, 0, 4, 0) };
            string? tone = value.StartsWith("+ ", StringComparison.Ordinal) ? "DiffAdded" :
                value.StartsWith("- ", StringComparison.Ordinal) ? "DiffRemoved" : null;
            if (tone is not null)
            {
                paragraph.SetResourceReference(TextElement.BackgroundProperty, tone);
                paragraph.SetResourceReference(TextElement.ForegroundProperty, tone + "Ink");
            }
            document.Blocks.Add(paragraph);
        }
        view.Document = document;
    }
}
