using Clayzor.Lib.Entities.Tree;

namespace Kesco.App.Web.BudgetLines.Services;

/// <summary>Элемент протокола Clayzor с кодом и полной подписью.</summary>
public sealed record BudgetLineItem(int value, string label);

/// <summary>Формирует результаты выбора без повторного чтения подписей получателем.</summary>
public static class BudgetLineResult
{
    /// <summary>Возвращает элементы returnFormat=items в детерминированном порядке.</summary>
    public static BudgetLineItem[] Items(IEnumerable<BranchChoice> rows) => rows.OrderBy(x => x.Id)
        .Select(x => new BudgetLineItem(x.Id, x.Name)).ToArray();

    /// <summary>Возвращает legacy-строку с U+001F между кодом и именем и U+001E между записями.</summary>
    public static string Legacy(IEnumerable<BranchChoice> rows)
    {
        var ordered = rows.OrderBy(x => x.Id).ToArray();
        if (ordered.Length == 0) return "-1\u001f";
        if (ordered.Any(x => x.Name.IndexOfAny(['\u001e', '\u001f']) >= 0))
            throw new FormatException("Название содержит служебный разделитель V3.");
        return string.Join("\u001e", ordered.Select(x => $"{x.Id}\u001f{x.Name}"));
    }
}
