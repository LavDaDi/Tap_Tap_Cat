using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace TapTapCat;

internal static class AssistantFiles
{
    internal static readonly ModelTool ReadTool = ModelTool.Create("read_attachment",
        "Read a numbered part, or a PDF page, of a user attachment. First part is 1.",
        ("index", "integer"), ("part", "integer"));

    internal static string ReadAttachment(System.Collections.Generic.IReadOnlyList<JobFile> files, int index, int part)
    {
        if (index < 1 || index > files.Count)
            throw new ArgumentException("Выбери одно из приложенных вложений.");
        return Read(files[index - 1], part);
    }

    internal static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".txt" or ".md" or ".csv" or ".docx" or ".pdf";

    internal static JobFile Import(string root, string source)
    {
        if (!Supports(source))
            throw new ArgumentException("Поддерживаются TXT, Markdown, CSV, DOCX и PDF.");
        using var input = File.OpenRead(source);
        if (input.Length > 25 * 1024 * 1024)
            throw new ArgumentException("Максимальный размер одного вложения — 25 МБ.");
        Directory.CreateDirectory(root);
        string destination = Path.Combine(root, Guid.NewGuid().ToString("N") + Path.GetExtension(source));
        using var output = new FileStream(destination, FileMode.CreateNew);
        input.CopyTo(output);
        return new(Path.GetFileName(source), destination);
    }

    internal static string Read(JobFile file, int part)
    {
        if (part < 1)
            throw new ArgumentException("Номер страницы или части начинается с 1.");
        const int length = 12000;
        if (Path.GetExtension(file.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            using var pdf = PdfDocument.Open(file.Path);
            if (part > pdf.NumberOfPages)
                throw new ArgumentException($"В PDF {pdf.NumberOfPages} страниц.");
            string content = ContentOrderTextExtractor.GetText(pdf.GetPage(part));
            if (string.IsNullOrWhiteSpace(content))
                content = "[На этой странице отсутствует текстовый слой.]";
            return $"{file.Name} — страница {part} из {pdf.NumberOfPages}\n{content[..Math.Min(length, content.Length)]}";
        }

        string text = Path.GetExtension(file.Name).Equals(".docx", StringComparison.OrdinalIgnoreCase)
            ? ReadWord(file.Path) : File.ReadAllText(file.Path);
        int parts = Math.Max(1, (text.Length + length - 1) / length);
        if (part > parts)
            throw new ArgumentException($"В документе {parts} частей.");
        int start = (part - 1) * length;
        return $"{file.Name} — часть {part} из {parts}\n{text.Substring(start, Math.Min(length, text.Length - start))}";
    }

    internal static string ReadWord(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("word/document.xml") ?? throw new InvalidDataException("В DOCX отсутствует основной текст.");
        if (entry.Length > 25 * 1024 * 1024)
            throw new InvalidDataException("Распакованный текст DOCX слишком велик.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader);
        XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        return string.Join("\n", document.Descendants(word + "p").Select(p => string.Concat(p.Descendants(word + "t").Select(t => t.Value))));
    }

    internal static JobFile Save(string folder, string id, string name, string content)
    {
        if (name.Length > 100 || name != Path.GetFileName(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Path.GetExtension(name).ToLowerInvariant() is not (".txt" or ".md" or ".csv"))
            throw new ArgumentException("Укажи название файла с расширением TXT, MD или CSV, без пути.");
        if (content.Length > 100000)
            throw new ArgumentException("Результат слишком большой для одного файла.");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, id + "-" + name);
        if (!File.Exists(target))
        {
            File.WriteAllText(target + ".tmp", content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.Move(target + ".tmp", target, overwrite: false);
        }
        return new(name, target);
    }
}
