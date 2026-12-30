using System.Globalization;
using System.Text.Json;
using Clayzor.Lib.Entities.BudgetLines;
using Clayzor.Lib.Entities.Tree;
using Clayzor.Lib.Web.Controls.Components.Tree.DataSources;
using Clayzor.Lib.Web.Controls.Components.Tree.Models;
using Clayzor.Lib.Web.Controls.Components.Tree.State;
using Dapper;

namespace Kesco.App.Web.BudgetLines.Services;

internal sealed class BudgetLineTree(BudgetLineDirectory data, int actor, BudgetLineEntry entry, ClayTreeState initial,
    Func<IReadOnlySet<string>?> expanded, Func<string> input, Func<Task> changed, CancellationToken lifetime,
    bool readOnly) : IClayTreeDataSource, IClayTreeStateStore
{
    internal readonly Dictionary<int, BudgetLine> Rows = [];
    internal bool Starts = entry.Starts;
    internal int? Count;
    internal bool Failed;
    internal bool Loading;
    internal int Revision;
    internal string Applied = "";
    private HashSet<int>? _matches;
    private Func<DynamicParameters, string?>? _filter;
    private bool _additionalRoots;
    private readonly SemaphoreSlim _writes = new(1, 1);
    private string? _last;

    internal void Remember(IReadOnlySet<string> open, int? selected)
    {
        initial.ExpandedIds = [.. open];
        initial.SelectedIds = selected.HasValue ? [selected.Value.ToString(CultureInfo.InvariantCulture)] : [];
    }

    internal static ClayTreeState Parse(string? state)
    {
        var result = new ClayTreeState();
        if (string.IsNullOrWhiteSpace(state)) return result;
        if (!state.TrimStart().StartsWith('{'))
        {
            var parts = state.Split('|', 2);
            result.ExpandedIds = BranchChoice.Codes(parts[0]).Select(x => x.ToString(CultureInfo.InvariantCulture)).ToHashSet();
            result.SelectedIds = parts.Length == 2
                ? BranchChoice.Codes(parts[1]).Take(1).Select(x => x.ToString(CultureInfo.InvariantCulture)).ToHashSet() : [];
            return result;
        }
        try
        {
            using var json = JsonDocument.Parse(state);
            var core = json.RootElement.GetProperty("core");
            HashSet<string> Ids(string key) => core.TryGetProperty(key, out var values)
                ? values.EnumerateArray().Select(x => x.ToString()).Where(x => int.TryParse(x, out var id) && id > 0)
                    .Take(1000).ToHashSet()
                : [];
            result.ExpandedIds = Ids("open");
            result.SelectedIds = Ids("selected").Take(1).ToHashSet();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or JsonException or InvalidOperationException)
        {
            return new ClayTreeState();
        }
        return result;
    }

    internal static string Encode(ClayTreeState state)
    {
        var open = state.ExpandedIds?.Select(x => int.TryParse(x, out var id) && id > 0 ? id : 0)
            .Where(x => x > 0).Distinct().Order().ToList() ?? [];
        var selected = state.SelectedIds.FirstOrDefault();
        string Build() => string.Join(',', open) + (selected == null ? "" : "|" + selected);
        while (Build().Length > 1000 && open.Count > 0) open.RemoveAt(open.Count - 1);
        return Build();
    }

    private ClayTreeNode Node(BudgetLine row, ClayTreeNode? parent, bool branch = false)
    {
        if (_matches != null) row = row with { Match = _matches.Contains(row.Id) };
        Rows[row.Id] = row;
        return new()
        {
            Id = row.Id.ToString(CultureInfo.InvariantCulture), RawId = row.Id, Text = row.Name,
            Parent = parent, ParentId = row.VisibleParent, Level = (parent?.Level ?? -1) + 1,
            Left = row.L, Right = row.R, HasChildren = row.HasChildren,
            IsExpanded = branch, IsLoaded = branch, IsMatch = row.Match, HasMatchChildren = branch
        };
    }

    internal async Task<bool> StillMatches(int id, CancellationToken ct)
    {
        if (Failed) return false;
        if (_matches == null) return true;
        if (!_matches.Contains(id)) return false;
        var generation = Revision;
        var rows = await data.Read(actor, entry.RootId, BudgetLineRead.Filter, ct,
            phrase: Applied, starts: Starts, treeFilter: _filter);
        return generation == Revision && rows.Any(x => x.Id == id && x.Match);
    }

    /// <inheritdoc />
    public async Task<ClayTreeLoadResult> LoadLevelAsync(ClayTreeLoadRequest request, CancellationToken ct = default)
    {
        if (lifetime.IsCancellationRequested) return new([]);
        if (request.Parent == null)
        {
            if (_additionalRoots) { _additionalRoots = false; return new([]); }
            Revision++;
            Loading = Failed = false;
            Count = null;
            Applied = "";
            _matches = null;
            _filter = null;
            Rows.Clear();
            await changed();
        }
        var generation = Revision;
        using var link = CancellationTokenSource.CreateLinkedTokenSource(lifetime, ct);
        try
        {
            var rows = await data.Read(actor, entry.RootId, BudgetLineRead.Level, link.Token,
                request.Parent?.RawId is int id ? id : 0);
            if (generation != Revision || link.IsCancellationRequested) return new([]);
            var result = rows.Select(x => Node(x, request.Parent)).ToArray();
            await changed();
            return new(result);
        }
        catch (OperationCanceledException) when (link.IsCancellationRequested) { return new([]); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or FormatException or UnauthorizedAccessException)
        {
            if (generation == Revision) { Failed = true; Count = null; await changed(); }
            return new([], "Не удалось прочитать уровень. Обновите дерево.");
        }
    }

    /// <inheritdoc />
    public async Task<ClayTreeLoadResult> LoadFilteredAsync(string whereClause, DynamicParameters dp, int max,
        CancellationToken ct = default)
    {
        if (lifetime.IsCancellationRequested) return new([]);
        var generation = ++Revision;
        Loading = true;
        using var link = CancellationTokenSource.CreateLinkedTokenSource(lifetime, ct);
        try
        {
            var rows = await data.Read(actor, entry.RootId, BudgetLineRead.Filter, link.Token,
                phrase: input(), starts: Starts,
                treeFilter: args => { args.AddDynamicParams(dp); return whereClause; });
            if (generation != Revision || link.IsCancellationRequested) return new([]);
            Failed = false;
            _matches = rows.Where(x => x.Match).Select(x => x.Id).ToHashSet();
            _filter = args => { args.AddDynamicParams(dp); return whereClause; };
            Applied = input();
            Count = rows.FirstOrDefault(x => x.Match)?.Total ?? 0;
            Rows.Clear();
            _additionalRoots = true;
            if (rows.Length == 0) return new([]);
            var parents = rows.Select(x => x.VisibleParent).ToHashSet();
            return new(rows.Select(x => Node(x, null, parents.Contains(x.Id))).ToArray());
        }
        catch (OperationCanceledException) when (link.IsCancellationRequested) { return new([]); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or FormatException or UnauthorizedAccessException)
        {
            if (generation == Revision) { Rows.Clear(); Count = null; Failed = true; _additionalRoots = false; }
            return new([], "Поиск не выполнен. Обновите дерево, чтобы повторить чтение.");
        }
        finally
        {
            if (generation == Revision && !lifetime.IsCancellationRequested) { Loading = false; await changed(); }
        }
    }

    /// <inheritdoc />
    public Task<ClayTreeState?> LoadAsync(string treeId, CancellationToken ct = default) =>
        Task.FromResult<ClayTreeState?>(Count == null ? initial : null);

    /// <inheritdoc />
    public async Task SaveAsync(string treeId, ClayTreeState state, CancellationToken ct = default)
    {
        if (readOnly || entry.Mode != 0 || entry.Id != 0 || entry.Selected.Length != 0 || entry.RootId.HasValue ||
            Failed || Count != null || Loading || lifetime.IsCancellationRequested) return;
        var open = state.ExpandedIds ?? expanded();
        if (open == null) return;
        state.ExpandedIds = [.. open];
        initial.ExpandedIds = [.. open];
        initial.SelectedIds = [.. state.SelectedIds];
        var value = Encode(state);
        await _writes.WaitAsync(ct);
        try
        {
            if (lifetime.IsCancellationRequested || value == _last) return;
            await data.SaveState(actor, entry.Clid, value);
            _last = value;
        }
        catch (Microsoft.Data.SqlClient.SqlException) { /* Настройки не меняют исход бизнес-операции. */ }
        finally { _writes.Release(); }
    }
}
