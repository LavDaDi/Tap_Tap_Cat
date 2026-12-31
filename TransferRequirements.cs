using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed class TransferPlanConflictException(string message) : ArgumentException(message);

internal sealed record TransferRequirements(int? Count, bool NewFolder, string[] Formats)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Quantity = new(
        @"\b(?<count>[0-9]{1,3}|один|одну|одного|два|две|двух|три|тр[ёе]х|четыре|четыр[ёе]х|пять|пяти|one|two|three|four|five)\s+(?:файл\w*|документ\w*|папк\w*|верс\w*|files?|folders?|versions?)\b|\b(?<pair>оба|обе|обоих|обеих|both)\b",
        Options);
    private static readonly Regex Folder = new(
        @"\b(?:(?:созда[йть]+|сдела[йть]+)\s+(?:нов\w*\s+)?(?:папк\w*|каталог\w*)|(?:в|внутрь|внутри)\s+(?:одну|нов\w*|свеж\w*)\s+(?:папк\w*|каталог\w*)|(?:create|make|into|in)\s+(?:a\s+)?(?:new|one)\s+folder)\b",
        Options);
    private static readonly Regex Format = new(@"\b(?:txt|тхт|pdf|пдф|docx?|xlsx?|pptx?|csv|png|jpe?g)\b", Options);

    internal static TransferRequirements From(IEnumerable<string> messages)
    {
        int? count = null;
        bool newFolder = false;
        string[] formats = [];
        foreach (string message in messages)
        {
            var matches = Quantity.Matches(message);
            if (matches.Count > 0)
            {
                var match = matches[^1];
                string value = match.Groups["count"].Value.ToLowerInvariant();
                count = match.Groups["pair"].Success ? 2 : value switch
                {
                    "один" or "одну" or "одного" or "one" => 1,
                    "два" or "две" or "двух" or "two" => 2,
                    "три" or "трёх" or "трех" or "three" => 3,
                    "четыре" or "четырёх" or "четырех" or "four" => 4,
                    "пять" or "пяти" or "five" => 5,
                    _ => int.Parse(value, CultureInfo.InvariantCulture)
                };
                formats = Format.Matches(message).Select(item => item.Value.ToLowerInvariant() switch
                {
                    "тхт" => "txt",
                    "пдф" => "pdf",
                    var extension => extension
                }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (formats.Length != count)
                    formats = [];
            }
            if (Regex.IsMatch(message, @"\b(?:без\s+(?:новой\s+)?папки|не\s+создавай\s+папку|without\s+(?:a\s+)?(?:new\s+)?folder)\b", Options))
                newFolder = false;
            else if (Folder.IsMatch(message))
                newFolder = true;
        }
        return new(count, newFolder, formats);
    }

    internal void Verify(string[] names, bool createsFolder)
    {
        if (Count is { } count && names.Length != count)
            throw new TransferPlanConflictException(L($"Запрошено объектов: {count}. В плане: {names.Length}.",
                $"The request specifies {count} items. The plan selects {names.Length}."));
        if (NewFolder && !createsFolder)
            throw new TransferPlanConflictException(L("Пользователь попросил создать папку для этих файлов.",
                "The user asked for a new folder for these files."));
        if (Formats.Length > 0 && !Formats.All(format => names.Any(name =>
                Path.GetExtension(name).Equals("." + format, StringComparison.OrdinalIgnoreCase))))
            throw new TransferPlanConflictException(L($"В плане должны быть все указанные форматы: {string.Join(", ", Formats)}.",
                $"The plan must include all requested formats: {string.Join(", ", Formats)}."));
    }
}
