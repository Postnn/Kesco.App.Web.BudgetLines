using System.Globalization;
using Clayzor.Lib.Entities.BudgetLines;
using Clayzor.Lib.Entities.Tree;
using Clayzor.Lib.Web.Controls.Services;
using Microsoft.AspNetCore.WebUtilities;

namespace Kesco.App.Web.BudgetLines.Services;

/// <summary>Параметры одного окна справочника или карточки статьи бюджета.</summary>
public sealed record BudgetLineEntry(int Clid, int Id, int Mode, string? Request, bool Items, bool Mvc,
    int[] Selected, string Search, bool Starts, int? RootId, bool SearchMode, BudgetLineAction Action, int? ParentId,
    string? TreeTemplate)
{
    /// <summary>Сохраняет контекст области при переходе к карточке или дереву.</summary>
    public string Address(string path, string key, int id)
    {
        var query = new Dictionary<string, string?> { ["clid"] = Clid.ToString(CultureInfo.InvariantCulture) };
        if (key.Length > 0) query[key] = id.ToString(CultureInfo.InvariantCulture);
        if (RootId.HasValue) query["blineroot"] = RootId.Value.ToString(CultureInfo.InvariantCulture);
        return QueryHelpers.AddQueryString(path, query);
    }

    /// <summary>Разбирает поддерживаемые параметры один раз и отклоняет смешение протоколов и режимов.</summary>
    public static BudgetLineEntry Parse(Uri address, IConfiguration config, bool card = false)
    {
        var query = ClayPageQuery.Parse(address, "clid", "id", "parentId", "copyID", "return", "returnFormat",
            "requestId", "returnOrigin", "returnAck", "callbackUrl", "callbackKey", "control", "mvc",
            "selectedid", "blineroot", "BLinesrchmode", "BLineTreeTemplate", "_BLineTreeTemplate", "search", "howSearch");
        string? Read(string key) => query.TryGetValue(key, out var value) ? value.ToString() : null;
        static int Number(string? text, int fallback = 0) => int.TryParse(text ?? fallback.ToString(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var id) ? id : throw new FormatException("Неверный код статьи или режим.");
        var id = Number(Read("id"));
        var parentId = Read("parentId") == null ? (int?)null : Number(Read("parentId"));
        var copyId = Read("copyID") == null ? (int?)null : Number(Read("copyID"));
        var root = Read("blineroot") == null ? (int?)null : Number(Read("blineroot"));
        var mode = Number(Read("return"));
        var request = Read("requestId");
        var clay = request != null || Read("returnOrigin") != null || Read("returnAck") != null;
        var mvc = new[] { "mvc", "callbackUrl", "callbackKey", "control" }.Any(query.ContainsKey);
        var selected = BranchChoice.Codes(Read("selectedid"));
        var searchMode = Read("BLinesrchmode");
        if (mode is < 0 or > 3 || selected.Length > 1000 || selected.Length > 0 && mode is not (2 or 3) ||
            root is <= 0 || parentId is <= 0 || copyId is <= 0 ||
            Read("returnFormat") is not (null or "items") || Read("returnFormat") != null && !clay && !mvc ||
            mode == 0 && (clay || mvc) || clay && (mvc || !Guid.TryParseExact(request, "N", out _) ||
                Read("returnAck") is not (null or "1") ||
                !ClayReturnOrigins.Allows(address, Read("returnOrigin"), ClayReturnOrigins.For(config, "BudgetLines"))) ||
            mvc && (Read("mvc") is not ("1" or "4") || string.IsNullOrWhiteSpace(Read("control")) ||
                string.IsNullOrWhiteSpace(Read("callbackUrl"))) ||
            searchMode != null && !searchMode.Equals("true", StringComparison.OrdinalIgnoreCase) && searchMode != "1" &&
                !searchMode.Equals("false", StringComparison.OrdinalIgnoreCase) && searchMode != "0" ||
            Read("howSearch") is not (null or "0" or "1"))
            throw new FormatException("Некорректный запрос справочника статей бюджета.");
        var action = BudgetLineAction.Edit;
        if (card)
        {
            if (mode != 0 || selected.Length > 0 || clay || mvc || Read("returnFormat") != null ||
                new[] { "id", "parentId", "copyID" }.Count(query.ContainsKey) > 1)
                throw new FormatException("Укажите один режим карточки статьи.");
            if (parentId.HasValue) action = BudgetLineAction.Create;
            else if (copyId.HasValue) { action = BudgetLineAction.Copy; id = copyId.Value; }
            else if (id == 0) action = BudgetLineAction.Create;
            if (action == BudgetLineAction.Create && parentId == null && root.HasValue)
                throw new FormatException("Создание верхней статьи вне ограниченной ветви недоступно.");
        }
        var clid = Number(Read("clid"));
        var treeTemplate = Read("BLineTreeTemplate") ?? (clid == 0 ? Read("_BLineTreeTemplate") : null);
        return new(clid, id, mode, request, Read("returnFormat") == "items", mvc, selected,
            Read("search") ?? "", Read("howSearch") == "1", root,
            searchMode?.Equals("true", StringComparison.OrdinalIgnoreCase) == true || searchMode == "1", action, parentId,
            treeTemplate);
    }
}
