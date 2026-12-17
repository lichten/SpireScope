using System.Reflection;
using System.Text.Json;

namespace StS2Shared.Services;

/// <summary>行動パターンの分岐の選択肢 1 つ。</summary>
/// <param name="Name">選択肢の技名（分岐先が分岐ならその要約）。</param>
/// <param name="Percent">乱数分岐の確率（例 <c>40%</c>）。重みが定数でない・条件分岐は null。</param>
/// <param name="Tags">「連続不可」などの制限。</param>
/// <param name="Condition">条件分岐の条件、または確率が変動する乱数分岐の補足。無ければ null。</param>
public sealed record MovePatternOption(string Name, string? Percent, IReadOnlyList<string> Tags, string? Condition);

/// <summary>
/// 行動パターンの 1 要素。<see cref="Type"/> は
/// <c>move</c>（技）／<c>ref</c>（既出の技・分岐へ戻る）／<c>start</c>（既出の技から始まる）／
/// <c>loop</c>（以降これを繰り返す）／<c>end</c>（以降の行動なし）／<c>random</c>（乱数分岐）／<c>cond</c>（条件分岐）。
/// </summary>
public sealed record MovePatternItem(
    string Type,
    string? Name,
    IReadOnlyList<string> Intents,
    bool Once,
    IReadOnlyList<MovePatternOption> Options);

/// <summary>行動パターンの 1 行。<see cref="Kind"/> は <c>initial</c>／<c>follow</c>／<c>special</c>。</summary>
public sealed record MovePatternLine(string Kind, string Label, IReadOnlyList<MovePatternItem> Items);

public sealed record MovePatternView(IReadOnlyList<MovePatternLine> Lines, string? Note, bool HasRandom);

/// <summary>
/// モンスターの行動パターン（<c>monster_move_graph.json</c> の遷移グラフ＋<c>monster_move_patterns.json</c> の手動注記）を、
/// 表示用の「流れ」に並べ替える。
///
/// 初手から <c>next</c> を辿って「A → B → C → A に戻る」の行にし、分岐はその場で選択肢を並べて、選択肢の先は別の行として続ける。
/// 初手から辿れないステート（スタン・復活など）は発動条件を見出しにした行にまとめる。
/// 並べ方は Web サイト（MemomemoSts2 の <c>services/MovePattern.php</c>）および Mac 版
/// （<c>MovePattern.swift</c>）と同一。**変更するときは 3 実装を揃える**（Mac 版はゴールデンテストで検証）。
/// </summary>
public static class MonsterMovePatternService
{
    sealed record Target(string State, string? When);

    sealed record Branch(string State, double? Weight, string? WeightHint, string Repeat, int? MaxRepeats, int Cooldown, string? ConditionHint);

    sealed record State(string Type, string? Move, IReadOnlyList<Target>? Next, bool NextIsList, bool Once, IReadOnlyList<Branch> Branches);

    sealed record Graph(IReadOnlyList<Target> Initial, IReadOnlyDictionary<string, State> States, IReadOnlyList<string> StateOrder, IReadOnlyList<string> Unreachable);

    sealed record Notes(
        IReadOnlyDictionary<string, (string En, string Ja)> Labels,
        IReadOnlyDictionary<string, (string En, string Ja)> Triggers,
        IReadOnlyList<string> Ignore,
        string PatternEn, string PatternJa);

    static readonly Notes EmptyNotes = new(
        new Dictionary<string, (string, string)>(), new Dictionary<string, (string, string)>(), [], "", "");

    static readonly IReadOnlyDictionary<string, string> _inherits;
    static readonly IReadOnlyDictionary<string, Graph> _graphs;
    static readonly IReadOnlyDictionary<string, Notes> _notes = LoadNotes();

    static MonsterMovePatternService() => (_graphs, _inherits) = LoadGraphs();

    /// <summary>ステートマシンを持たない派生モンスターの親 id（例 mysterious_knight → flail_knight）。無ければ null。</summary>
    public static string? GetParent(string monsterId) =>
        _inherits.TryGetValue(monsterId, out var p) ? p : null;

    static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static (IReadOnlyDictionary<string, Graph>, IReadOnlyDictionary<string, string>) LoadGraphs()
    {
        var graphs = new Dictionary<string, Graph>(StringComparer.OrdinalIgnoreCase);
        var inherits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var asm = Assembly.GetExecutingAssembly();
        var name = ResourceResolver.ResolveVersioned(asm, "monster_move_graph.json");
        if (name is null) return (graphs, inherits);
        using var stream = asm.GetManifestResourceStream(name)!;
        var doc = JsonDocument.Parse(stream);

        static List<Target> Targets(JsonElement arr) => arr.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object)
            .Select(e => new Target(Str(e, "state") ?? "", Str(e, "when"))).ToList();

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var o = prop.Value;
            if (Str(o, "inherits") is { } parent) { inherits[prop.Name] = parent; continue; }
            if (!o.TryGetProperty("states", out var ss) || ss.ValueKind != JsonValueKind.Object) continue;

            var states = new Dictionary<string, State>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var sp in ss.EnumerateObject())
            {
                var s = sp.Value;
                IReadOnlyList<Target>? next = null;
                bool nextIsList = false;
                if (s.TryGetProperty("next", out var nx))
                {
                    if (nx.ValueKind == JsonValueKind.String) next = [new Target(nx.GetString()!, null)];
                    else if (nx.ValueKind == JsonValueKind.Array) { next = Targets(nx); nextIsList = true; }
                }
                var branches = new List<Branch>();
                if (s.TryGetProperty("branches", out var bs) && bs.ValueKind == JsonValueKind.Array)
                    foreach (var b in bs.EnumerateArray())
                    {
                        if (b.ValueKind != JsonValueKind.Object) continue;
                        branches.Add(new Branch(
                            Str(b, "state") ?? "",
                            b.TryGetProperty("weight", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : null,
                            Str(b, "weightHint"),
                            Str(b, "repeat") ?? "",
                            b.TryGetProperty("maxRepeats", out var mr) && mr.ValueKind == JsonValueKind.Number ? mr.GetInt32() : null,
                            b.TryGetProperty("cooldown", out var cd) && cd.ValueKind == JsonValueKind.Number ? cd.GetInt32() : 0,
                            Str(b, "conditionHint")));
                    }
                states[sp.Name] = new State(
                    Str(s, "type") ?? "move", Str(s, "move"), next, nextIsList,
                    s.TryGetProperty("mustPerformOnce", out var once) && once.ValueKind == JsonValueKind.True,
                    branches);
                order.Add(sp.Name);
            }
            if (states.Count == 0) continue;

            var initial = o.TryGetProperty("initial", out var ini) && ini.ValueKind == JsonValueKind.Array ? Targets(ini) : [];
            var unreachable = o.TryGetProperty("unreachable", out var un) && un.ValueKind == JsonValueKind.Array
                ? un.EnumerateArray().Select(e => e.GetString() ?? "").ToList()
                : [];
            graphs[prop.Name] = new Graph(initial, states, order, unreachable);
        }
        return (graphs, inherits);
    }

    static IReadOnlyDictionary<string, Notes> LoadNotes()
    {
        var result = new Dictionary<string, Notes>(StringComparer.OrdinalIgnoreCase);
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(".Resources.monster_move_patterns.json", StringComparison.Ordinal));
        if (name is null) return result;
        using var stream = asm.GetManifestResourceStream(name)!;
        var doc = JsonDocument.Parse(stream);

        static Dictionary<string, (string, string)> Pairs(JsonElement o, string key)
        {
            var d = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            if (o.TryGetProperty(key, out var m) && m.ValueKind == JsonValueKind.Object)
                foreach (var p in m.EnumerateObject())
                    d[p.Name] = (Str(p.Value, "en") ?? "", Str(p.Value, "ja") ?? "");
            return d;
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var o = prop.Value;
            var ignore = o.TryGetProperty("ignore", out var ig) && ig.ValueKind == JsonValueKind.Array
                ? ig.EnumerateArray().Select(e => e.GetString() ?? "").ToList()
                : [];
            result[prop.Name] = new Notes(Pairs(o, "labels"), Pairs(o, "triggers"), ignore,
                Str(o, "patternEn") ?? "", Str(o, "patternJa") ?? "");
        }
        return result;
    }

    /// <summary>指定言語の文言。無ければもう一方の言語。どちらも無ければ null。</summary>
    static string? Pick((string En, string Ja) t, bool ja)
    {
        var s = ja ? (t.Ja.Length > 0 ? t.Ja : t.En) : (t.En.Length > 0 ? t.En : t.Ja);
        return s.Length > 0 ? s : null;
    }

    public static bool Has(string monsterId) =>
        _graphs.ContainsKey(monsterId) || (_inherits.TryGetValue(monsterId, out var p) && _graphs.ContainsKey(p));

    /// <summary>モンスターの行動パターンを表示用の行に並べる。グラフが無ければ null。</summary>
    public static MovePatternView? Build(string monsterId, bool japanese = false)
    {
        bool ja = japanese;
        var owner = monsterId;
        if (!_graphs.TryGetValue(owner, out var graph))
        {
            if (!_inherits.TryGetValue(monsterId, out var parent) || !_graphs.TryGetValue(parent, out graph)) return null;
            owner = parent;
        }
        var states = graph.States;
        // 注記はモンスター自身のもの。無ければ親（派生モンスター）のもの
        var notes = _notes.TryGetValue(monsterId, out var n) ? n
            : _notes.TryGetValue(owner, out var pn) ? pn : EmptyNotes;

        var combat = MonsterCombatService.Get(monsterId);
        var intentsByMove = (combat?.Moves ?? []).GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First().Intents);

        string? Label(string? raw) => raw is not null && notes.Labels.TryGetValue(raw, out var l) ? Pick(l, ja) : null;

        string MoveName(string id) =>
            MonsterCombatService.GetMoveName(monsterId, states.TryGetValue(id, out var st) && st.Move is not null ? st.Move : id, ja);

        // 分岐ステートは「ランダム（A／B）」のように選択肢の技名で表す
        string Name(string id)
        {
            if (!states.TryGetValue(id, out var st) || st.Type == "move") return MoveName(id);
            var opts = st.Branches
                .Select(b => !states.TryGetValue(b.State, out var t) || t.Type == "move" ? MoveName(b.State) : (ja ? "ランダム" : "Random"))
                .Distinct().ToList();
            var list = string.Join(ja ? "／" : " / ", opts.Take(3)) + (opts.Count > 3 ? "…" : "");
            var head = st.Type == "random" ? (ja ? "ランダム" : "Random") : (ja ? "条件分岐" : "Conditional");
            return ja ? $"{head}（{list}）" : $"{head} ({list})";
        }

        var shown = new HashSet<string>();     // 行の中に出した技ステート
        var expanded = new HashSet<string>();  // 選択肢を展開済みの分岐ステート
        var queue = new List<string>();        // 分岐の選択肢の先（あとで別の行にする）
        bool hasRandom = false;
        IReadOnlyList<string> noIntents = [];
        IReadOnlyList<MovePatternOption> noOptions = [];
        string condFallback = ja ? "条件付き" : "Conditional";

        MovePatternItem Simple(string type, string? name = null) => new(type, name, noIntents, false, noOptions);

        MovePatternItem BranchItem(string id)
        {
            var st = states[id];
            var options = new List<MovePatternOption>();
            if (st.Type == "random")
            {
                hasRandom = true;
                double sum = st.Branches.Sum(b => b.Weight ?? 0);
                bool numeric = st.Branches.All(b => b.Weight.HasValue) && sum > 0;
                foreach (var b in st.Branches)
                {
                    var tags = new List<string>();
                    if (b.Repeat == "CanRepeatXTimes" && b.MaxRepeats.HasValue)
                        tags.Add(ja ? $"連続{b.MaxRepeats}回まで" : $"up to {b.MaxRepeats} in a row");
                    else if (b.Repeat == "CannotRepeat") tags.Add(ja ? "連続不可" : "no repeat");
                    else if (b.Repeat == "UseOnlyOnce") tags.Add(ja ? "戦闘中1回のみ" : "once per combat");
                    if (b.Cooldown > 0)
                        tags.Add(ja ? $"使用後{b.Cooldown}手は選ばれない" : $"{b.Cooldown}-move cooldown");
                    options.Add(new MovePatternOption(
                        Name(b.State),
                        numeric ? $"{Math.Round(100 * b.Weight!.Value / sum, MidpointRounding.AwayFromZero)}%" : null,
                        tags,
                        b.WeightHint is not null ? Label(b.WeightHint) ?? (ja ? "確率は状況で変動" : "Chance varies") : null));
                    queue.Add(b.State);
                }
                return new MovePatternItem("random", null, noIntents, false, options);
            }
            foreach (var b in st.Branches)
            {
                options.Add(new MovePatternOption(Name(b.State), null, [], Label(b.ConditionHint) ?? condFallback));
                queue.Add(b.State);
            }
            return new MovePatternItem("cond", null, noIntents, false, options);
        }

        // start から next を辿って 1 行ぶんの要素を作る
        List<MovePatternItem> Chain(string start)
        {
            var items = new List<MovePatternItem>();
            var cur = start;
            for (int guard = 0; guard < 64; guard++)
            {
                if (!states.TryGetValue(cur, out var st)) break;
                if (st.Type != "move")
                {
                    if (expanded.Contains(cur)) items.Add(Simple("ref", Name(cur)));
                    else { expanded.Add(cur); items.Add(BranchItem(cur)); }
                    break;
                }
                if (shown.Contains(cur))
                {
                    // 行の先頭がすでに出した技 = 「その技から始まり、以降は同じ流れ」
                    items.Add(Simple(items.Count > 0 ? "ref" : "start", Name(cur)));
                    break;
                }
                shown.Add(cur);
                items.Add(new MovePatternItem("move", Name(cur),
                    intentsByMove.TryGetValue(st.Move ?? cur, out var its) ? its : noIntents, st.Once, noOptions));
                if (st.Next is null) { items.Add(Simple("end")); break; }
                if (st.NextIsList)
                {
                    // 条件付きの次ステート
                    var options = new List<MovePatternOption>();
                    foreach (var c in st.Next)
                    {
                        options.Add(new MovePatternOption(Name(c.State), null, [], Label(c.When) ?? condFallback));
                        queue.Add(c.State);
                    }
                    items.Add(new MovePatternItem("cond", null, noIntents, false, options));
                    break;
                }
                var next = st.Next[0].State;
                if (next == cur) { items.Add(Simple("loop")); break; }
                cur = next;
            }
            return items;
        }

        var lines = new List<MovePatternLine>();

        string FollowLabel(string id) =>
            states[id].Type == "move" ? (ja ? $"「{Name(id)}」の後" : $"After {Name(id)}") : Name(id);

        // 分岐の選択肢の先（まだ出していないもの）
        void DrainQueue()
        {
            for (int i = 0; i < queue.Count; i++)
            {
                var id = queue[i];
                if (shown.Contains(id) || expanded.Contains(id) || !states.ContainsKey(id)) continue;
                var label = FollowLabel(id);
                lines.Add(new MovePatternLine("follow", label, Chain(id)));
            }
        }

        // 初手
        foreach (var c in graph.Initial)
        {
            var opening = ja ? "初手" : "Opening";
            var label = c.When is null ? opening
                : ja ? $"{opening}（{Label(c.When) ?? condFallback}）" : $"{opening} ({Label(c.When) ?? condFallback})";
            lines.Add(new MovePatternLine("initial", label, Chain(c.State)));
        }
        DrainQueue();

        // 初手から辿れないステート（スタン・復活など）。他の辿れないステートから指されていないものを起点にする
        var unreachable = graph.Unreachable.Where(u => !notes.Ignore.Contains(u) && states.ContainsKey(u)).ToList();
        var targeted = new HashSet<string>();
        foreach (var u in unreachable)
        {
            var st = states[u];
            foreach (var t in st.Next ?? [])
                if (t.State != u) targeted.Add(t.State);
            foreach (var b in st.Branches) targeted.Add(b.State);
        }
        foreach (var u in unreachable.Where(u => !targeted.Contains(u)).Concat(unreachable.Where(targeted.Contains)))
        {
            if (shown.Contains(u) || expanded.Contains(u)) continue;
            var label = notes.Triggers.TryGetValue(u, out var t) ? Pick(t, ja) : null;
            lines.Add(new MovePatternLine("special", label ?? (ja ? "特殊な状況" : "Special"), Chain(u)));
            DrainQueue();
        }

        var note = Pick((notes.PatternEn, notes.PatternJa), ja);
        return new MovePatternView(lines, note, hasRandom);
    }
}
