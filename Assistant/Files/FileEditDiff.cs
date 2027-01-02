using System;
using System.Text;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal static class FileEditDiff
{
    internal static string Compare(string before, string after)
    {
        string[] oldLines = before.Split('\n');
        string[] newLines = after.Split('\n');
        var result = new StringBuilder();
        int start = 0;
        int oldEnd = oldLines.Length;
        int newEnd = newLines.Length;
        while (start < oldEnd && start < newEnd && oldLines[start] == newLines[start])
        {
            result.Append("  ").AppendLine(oldLines[start]);
            start++;
        }
        while (oldEnd > start && newEnd > start && oldLines[oldEnd - 1] == newLines[newEnd - 1])
        {
            oldEnd--;
            newEnd--;
        }

        int oldCount = oldEnd - start;
        int newCount = newEnd - start;
        if ((long)oldCount * newCount <= 1_000_000 && oldCount > 0 && newCount > 0)
        {
            var lengths = new int[oldCount + 1, newCount + 1];
            for (int i = oldCount - 1; i >= 0; i--)
                for (int j = newCount - 1; j >= 0; j--)
                    lengths[i, j] = oldLines[start + i] == newLines[start + j] ? lengths[i + 1, j + 1] + 1
                        : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);

            int oldIndex = 0, newIndex = 0;
            while (oldIndex < oldCount || newIndex < newCount)
            {
                if (oldIndex < oldCount && newIndex < newCount &&
                    oldLines[start + oldIndex] == newLines[start + newIndex])
                {
                    result.Append("  ").AppendLine(oldLines[start + oldIndex++]);
                    newIndex++;
                }
                else if (oldIndex < oldCount && (newIndex == newCount ||
                    lengths[oldIndex + 1, newIndex] >= lengths[oldIndex, newIndex + 1]))
                    result.Append("- ").AppendLine(oldLines[start + oldIndex++]);
                else
                    result.Append("+ ").AppendLine(newLines[start + newIndex++]);
            }
        }
        else
        {
            for (int i = start; i < oldEnd; i++)
                result.Append("- ").AppendLine(oldLines[i]);
            for (int i = start; i < newEnd; i++)
                result.Append("+ ").AppendLine(newLines[i]);
        }
        for (int i = oldEnd; i < oldLines.Length; i++)
            result.Append("  ").AppendLine(oldLines[i]);

        if (before.EndsWith('\n') != after.EndsWith('\n'))
            result.AppendLine(after.EndsWith('\n') ? L("⟶ Добавлен перевод строки в конце файла.", "⟶ Added a final newline.")
                : L("⟶ Удалён перевод строки в конце файла.", "⟶ Removed the final newline."));
        return result.ToString();
    }
}
