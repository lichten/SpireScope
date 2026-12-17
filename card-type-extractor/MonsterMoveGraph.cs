using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// モンスターの行動遷移グラフ（monster_move_graph.json）の抽出。
//
// 各 MonsterModel の GenerateMoveStateMachine() は、行動 AI を明示的な有向グラフとして組み立てる:
//   new MoveState("X_MOVE", cb, intents)            … 技ノード
//   a.FollowUpState = b                              … 固定遷移
//   new RandomBranchState("ID").AddBranch(s, …)      … 重み付き乱数分岐（連続制限・クールダウン付き）
//   new ConditionalBranchState("ID").AddState(s, λ)  … 条件分岐（上から順に最初に真のもの）
//   new MonsterMoveStateMachine(states, initial)     … 初手
// これを IL の抽象実行（スタック＋ローカル変数。前方分岐は合流点でマージ）で復元する。
// 条件ラムダ・非定数の重みは中身を解釈せず、参照メンバー名などを「ヒント」として出力する
// （文言は手動管理の monster_move_patterns.json で注記する）。
static class MonsterMoveGraph
{
    // ---------- IL デコード ----------

    public readonly record struct Ins(int Offset, OpCode Op, object? Operand);

    static readonly Dictionary<short, OpCode> OpMap = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    /// <summary>
    /// MoveState の生 ID → 技 id（monster_combat.json の <c>moves[].id</c> と共通）。
    /// 末尾の <c>_MOVE</c> と、同じ技の 2 個目以降のステートに付く連番（<c>THRASH2</c>・<c>TACKLE_3</c>・
    /// <c>JAB_MOVE_2</c>）を落とす。ゲームの図鑑（GenerateBestiaryMoveList）も連番付きを同じ技の重複として扱う。
    /// </summary>
    public static string MoveId(string raw)
    {
        var id = raw.EndsWith("_MOVE") ? raw[..^5] : raw;
        id = Regex.Replace(id, @"_?\d+$", "");
        if (id.EndsWith("_MOVE")) id = id[..^5];
        return id.Length > 0 ? id : raw;
    }

    public static List<Ins> Decode(byte[] il)
    {
        var list = new List<Ins>();
        int i = 0;
        while (i < il.Length)
        {
            int start = i;
            short code = il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i];
            i += il[i] == 0xFE ? 2 : 1;
            if (!OpMap.TryGetValue(code, out var op)) break;
            object? operand = null;
            switch (op.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget: operand = i + 1 + (sbyte)il[i]; i += 1; break;
                case OperandType.ShortInlineI: operand = (int)(sbyte)il[i]; i += 1; break;
                case OperandType.ShortInlineVar: operand = (int)il[i]; i += 1; break;
                case OperandType.InlineBrTarget: operand = i + 4 + BitConverter.ToInt32(il, i); i += 4; break;
                case OperandType.InlineI8: operand = BitConverter.ToInt64(il, i); i += 8; break;
                case OperandType.ShortInlineR: operand = BitConverter.ToSingle(il, i); i += 4; break;
                case OperandType.InlineR: operand = BitConverter.ToDouble(il, i); i += 8; break;
                case OperandType.InlineVar: operand = (int)BitConverter.ToUInt16(il, i); i += 2; break;
                case OperandType.InlineSwitch:
                {
                    int n = BitConverter.ToInt32(il, i);
                    int end = i + 4 + 4 * n;
                    operand = Enumerable.Range(0, n).Select(k => end + BitConverter.ToInt32(il, i + 4 + 4 * k)).ToArray();
                    i = end;
                    break;
                }
                default: operand = BitConverter.ToInt32(il, i); i += 4; break; // トークン / InlineI
            }
            list.Add(new Ins(start, op, operand));
        }
        return list;
    }

    // ---------- メタデータ名前解決 ----------

    sealed class NameProvider(MetadataReader mr) : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string e, ArrayShape s) => e + "[,]";
        public string GetByReferenceType(string e) => e + "&";
        public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
        public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
        public string GetGenericMethodParameter(object? c, int i) => "!!" + i;
        public string GetGenericTypeParameter(object? c, int i) => "!" + i;
        public string GetModifiedType(string m, string u, bool r) => u;
        public string GetPinnedType(string e) => e;
        public string GetPointerType(string e) => e + "*";
        public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
        public string GetSZArrayType(string e) => e + "[]";
        public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => r.GetString(r.GetTypeDefinition(h).Name);
        public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => r.GetString(r.GetTypeReference(h).Name);
        public string GetTypeFromSpecification(MetadataReader r, object? c, TypeSpecificationHandle h, byte k) =>
            r.GetTypeSpecification(h).DecodeSignature(this, c);
        public MetadataReader Reader => mr;
    }

    public sealed record MethodRef(string DeclType, string Name, string[] ParamTypes, bool HasThis, bool ReturnsVoid,
        MethodDefinitionHandle? Def);

    sealed class Names(MetadataReader mr)
    {
        readonly NameProvider _p = new(mr);
        readonly Dictionary<int, MethodRef?> _cache = new();

        public string TypeName(EntityHandle h)
        {
            try
            {
                var full = h.Kind switch
                {
                    HandleKind.TypeDefinition => mr.GetString(mr.GetTypeDefinition((TypeDefinitionHandle)h).Name),
                    HandleKind.TypeReference => mr.GetString(mr.GetTypeReference((TypeReferenceHandle)h).Name),
                    HandleKind.TypeSpecification => mr.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(_p, null),
                    _ => "",
                };
                int lt = full.IndexOf('<');           // List`1<MonsterState> → List`1
                return lt > 0 ? full[..lt] : full;
            }
            catch { return ""; }
        }

        public MethodRef? Method(int token)
        {
            if (_cache.TryGetValue(token, out var c)) return c;
            MethodRef? r = null;
            try
            {
                var h = MetadataTokens.EntityHandle(token);
                if (h.Kind == HandleKind.MethodSpecification)
                    h = mr.GetMethodSpecification((MethodSpecificationHandle)h).Method;
                if (h.Kind == HandleKind.MethodDefinition)
                {
                    var md = mr.GetMethodDefinition((MethodDefinitionHandle)h);
                    var sig = md.DecodeSignature(_p, null);
                    r = new MethodRef(mr.GetString(mr.GetTypeDefinition(md.GetDeclaringType()).Name), mr.GetString(md.Name),
                        sig.ParameterTypes.ToArray(), sig.Header.IsInstance, sig.ReturnType == "Void", (MethodDefinitionHandle)h);
                }
                else if (h.Kind == HandleKind.MemberReference)
                {
                    var m = mr.GetMemberReference((MemberReferenceHandle)h);
                    var sig = m.DecodeMethodSignature(_p, null);
                    r = new MethodRef(TypeName(m.Parent), mr.GetString(m.Name),
                        sig.ParameterTypes.ToArray(), sig.Header.IsInstance, sig.ReturnType == "Void", null);
                }
            }
            catch { }
            return _cache[token] = r;
        }

        public string Field(int token)
        {
            try
            {
                var h = MetadataTokens.EntityHandle(token);
                if (h.Kind == HandleKind.FieldDefinition) return mr.GetString(mr.GetFieldDefinition((FieldDefinitionHandle)h).Name);
                if (h.Kind == HandleKind.MemberReference) return mr.GetString(mr.GetMemberReference((MemberReferenceHandle)h).Name);
            }
            catch { }
            return "";
        }

        public string UserString(int token)
        {
            try { return mr.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF)); } catch { return ""; }
        }

        /// <summary>トークンの表示名（--dump-il 用）。</summary>
        public string Describe(int token)
        {
            var h = MetadataTokens.EntityHandle(token);
            switch (h.Kind)
            {
                case HandleKind.MethodDefinition or HandleKind.MemberReference or HandleKind.MethodSpecification:
                    var m = Method(token);
                    if (m != null) return $"{m.DeclType}::{m.Name}({string.Join(",", m.ParamTypes)})";
                    var f = Field(token);
                    return f.Length > 0 ? f : $"?{token:x8}";
                case HandleKind.FieldDefinition: return Field(token);
                default: return TypeName(h);
            }
        }
    }

    static List<Ins>? Body(PEReader pe, MetadataReader mr, MethodDefinitionHandle h)
    {
        var md = mr.GetMethodDefinition(h);
        if (md.RelativeVirtualAddress == 0) return null;
        var il = pe.GetMethodBody(md.RelativeVirtualAddress)?.GetILBytes();
        return il == null ? null : Decode(il);
    }

    // ---------- 抽象値 ----------

    abstract record Val;
    sealed record VUnk : Val { public static readonly VUnk I = new(); }
    sealed record VSelf : Val { public static readonly VSelf I = new(); }
    sealed record VStr(string S) : Val;
    sealed record VInt(int N) : Val;
    sealed record VFlt(float F) : Val;
    sealed record VFn(int Token) : Val;      // ldftn
    sealed record VDel(int Token) : Val;     // new Func<…>(obj, ftn)
    sealed record VExpr(string E) : Val;     // 条件に使われる式（メンバー名など）
    sealed record VStates(ImmutableList<Cand> C) : Val;

    sealed record Cand(Node N, string? When);

    sealed class Branch
    {
        public required Node Target;
        public float? Weight; public string? WeightHint;
        public string? Repeat; public int? MaxRepeats; public int Cooldown;
        public string? ConditionHint;
    }

    sealed class Node
    {
        public required string Id;        // グラフ上のキー（技は _MOVE を除いた生 ID）
        public required string Kind;      // move / random / conditional
        public string? Move;              // monster_combat.json のムーブ id（末尾数字も除去）
        public List<Cand> Next = new();
        public bool MustPerformOnce;
        public List<Branch> Branches = new();
    }

    sealed class Flow
    {
        public List<Val> Stack = new();
        public Dictionary<int, Val> Locals = new();
        public string? Cond;
        public Flow Clone() => new() { Stack = new(Stack), Locals = new(Locals), Cond = Cond };
    }

    static Val MergeVal(Val a, Val b)
    {
        if (a is VStates sa && b is VStates sb)
            return new VStates(sa.C.Concat(sb.C).Distinct().ToImmutableList());
        if (a is VUnk) return b;
        return a;
    }

    static Flow Merge(Flow a, Flow b)
    {
        var r = new Flow { Cond = a.Cond == b.Cond ? a.Cond : null };
        int n = Math.Min(a.Stack.Count, b.Stack.Count);
        for (int i = 0; i < n; i++)
            r.Stack.Add(MergeVal(a.Stack[a.Stack.Count - n + i], b.Stack[b.Stack.Count - n + i]));
        foreach (var k in a.Locals.Keys.Union(b.Locals.Keys))
            r.Locals[k] = a.Locals.TryGetValue(k, out var va)
                ? (b.Locals.TryGetValue(k, out var vb) ? MergeVal(va, vb) : va)
                : b.Locals[k];
        return r;
    }

    static string Strip(string n) => n.StartsWith("get_") ? n[4..] : n;
    static string Not(string e) =>
        e.StartsWith("!(") && e.EndsWith(')') ? e[2..^1]
        : e.StartsWith('!') && !e.Contains(' ') ? e[1..]
        : e.Contains(' ') ? "!(" + e + ")" : "!" + e;

    // 比較分岐（beq / bge / …）と比較演算（ceq / cgt / clt）の表示用記号
    static string CmpSymbol(string opName) => opName.Split('.')[0] switch
    {
        "beq" or "ceq" => "==", "bne" => "!=", "bge" => ">=", "bgt" or "cgt" => ">", "ble" => "<=", "blt" or "clt" => "<",
        var o => o,
    };

    static readonly string[] RepeatNames = ["CanRepeatForever", "CanRepeatXTimes", "CannotRepeat", "UseOnlyOnce"];

    // ---------- 1 モンスターの解析 ----------

    sealed class Result
    {
        public List<Node> Nodes = new();
        public List<Cand> Initial = new();
        public List<string> Warnings = new();
    }

    static Result Analyze(PEReader pe, MetadataReader mr, Names names, MethodDefinitionHandle gen)
    {
        var res = new Result();
        var ins = Body(pe, mr, gen);
        if (ins == null) return res;

        var props = new Dictionary<string, Val>(StringComparer.Ordinal);   // this.set_X(state) / this._x = state
        var pending = new Dictionary<int, Flow>();
        Flow? cur = new Flow();

        void Jump(int target, Flow f) =>
            pending[target] = pending.TryGetValue(target, out var e) ? Merge(e, f) : f;

        Val Pop() { if (cur!.Stack.Count == 0) return VUnk.I; var v = cur.Stack[^1]; cur.Stack.RemoveAt(cur.Stack.Count - 1); return v; }
        void Push(Val v) => cur!.Stack.Add(v);
        Val Tag(Val v) => v is VStates s && cur!.Cond != null
            ? new VStates(s.C.Select(c => c.When == null ? c with { When = cur.Cond } : c).ToImmutableList())
            : v;
        Val Load(int i) => Tag(cur!.Locals.TryGetValue(i, out var v) ? v : VUnk.I);
        static string? ExprOf(Val v) => v switch { VExpr e => e.E, VInt i => i.N.ToString(), _ => null };

        foreach (var x in ins)
        {
            if (pending.Remove(x.Offset, out var inc))
                cur = cur == null ? inc : Merge(cur, inc);
            if (cur == null) continue;   // 到達不能（直前が br/ret/throw で、ここへの分岐も未登録）

            var op = x.Op;
            string name = op.Name ?? "";

            // --- 定数・引数・ローカル ---
            if (name.StartsWith("ldc.i4"))
            {
                int v = x.Operand is int oi ? oi : name == "ldc.i4.m1" ? -1 : int.Parse(name[^1..]);
                Push(new VInt(v)); continue;
            }
            if (name == "ldc.r4") { Push(new VFlt((float)x.Operand!)); continue; }
            if (name == "ldstr") { Push(new VStr(names.UserString((int)x.Operand!))); continue; }
            if (name == "ldarg.0") { Push(VSelf.I); continue; }
            if (name.StartsWith("ldloc")) { Push(Load(x.Operand is int li ? li : int.Parse(name[^1..]))); continue; }
            if (name.StartsWith("stloc")) { cur.Locals[x.Operand is int si ? si : int.Parse(name[^1..])] = Pop(); continue; }
            if (name == "dup") { var v = Pop(); Push(v); Push(v); continue; }
            if (name == "ldftn") { Push(new VFn((int)x.Operand!)); continue; }

            // --- フィールド（this のステート保持フィールド / 条件に使うフィールド） ---
            if (name is "ldfld" or "ldflda")
            {
                var o = Pop(); var f = names.Field((int)x.Operand!);
                Push(o is VSelf ? (props.TryGetValue(f, out var pv) ? Tag(pv) : new VExpr(f))
                    : o is VExpr oe ? new VExpr(oe.E + "." + f) : VUnk.I);
                continue;
            }
            if (name == "stfld")
            {
                var v = Pop(); var o = Pop();
                if (o is VSelf && v is VStates) props[names.Field((int)x.Operand!)] = v;
                continue;
            }

            // --- 分岐 ---
            if (op.FlowControl == FlowControl.Cond_Branch && x.Operand is int[] targets)   // switch
            {
                var e = ExprOf(Pop());
                for (int k = 0; k < targets.Length; k++)
                {
                    var f = cur.Clone();
                    if (e != null) f.Cond = $"{e}={k}";
                    Jump(targets[k], f);
                }
                continue;
            }
            if (op.FlowControl == FlowControl.Cond_Branch)
            {
                string? taken = null;
                if (name.StartsWith("brtrue") || name.StartsWith("brfalse"))
                {
                    var e = Pop() is VExpr ve ? ve.E : null;
                    // 算術式（例 StarterMoveIdx % 3）は 0 との比較として表す
                    if (e != null && Regex.IsMatch(e, @" [%+\-*/] "))
                        taken = name.StartsWith("brtrue") ? $"{e} != 0" : $"{e} == 0";
                    else if (e != null) taken = name.StartsWith("brtrue") ? e : Not(e);
                }
                else
                {
                    var b = ExprOf(Pop()); var a = ExprOf(Pop());
                    if (a != null && b != null) taken = $"{a} {CmpSymbol(name)} {b}";
                }
                var f = cur.Clone();
                if (taken != null) { f.Cond = taken; cur.Cond = Not(taken); }
                Jump((int)x.Operand!, f);
                continue;
            }
            if (op.FlowControl == FlowControl.Branch) { Jump((int)x.Operand!, cur); cur = null; continue; }
            if (op.FlowControl is FlowControl.Return or FlowControl.Throw) { cur = null; continue; }

            // --- 比較（条件式として保持） ---
            if (name is "ceq" or "cgt" or "clt" or "cgt.un" or "clt.un")
            {
                var b = Pop(); var a = Pop();
                var ea = ExprOf(a); var eb = ExprOf(b);
                Push(a is VExpr && b is VInt { N: 0 } && name == "ceq" ? new VExpr(Not(ea!))
                    : (a is VExpr || b is VExpr) && ea != null && eb != null ? new VExpr($"{ea} {CmpSymbol(name)} {eb}")
                    : VUnk.I);
                continue;
            }
            if (name is "rem" or "add" or "sub" or "mul" or "div")
            {
                var b = Pop(); var a = Pop();
                var ea = ExprOf(a); var eb = ExprOf(b);
                var sym = name switch { "rem" => "%", "add" => "+", "sub" => "-", "mul" => "*", _ => "/" };
                Push((a is VExpr || b is VExpr) && ea != null && eb != null ? new VExpr($"{ea} {sym} {eb}") : VUnk.I);
                continue;
            }

            // --- 呼び出し ---
            if (name is "call" or "callvirt" or "newobj")
            {
                var m = names.Method((int)x.Operand!);
                if (m == null) { res.Warnings.Add($"unresolved call @{x.Offset:x4}"); Push(VUnk.I); continue; }
                var args = new Val[m.ParamTypes.Length];
                for (int k = args.Length - 1; k >= 0; k--) args[k] = Pop();

                if (name == "newobj")
                {
                    Push(NewObj(m, args));
                    continue;
                }

                var self = m.HasThis ? Pop() : null;
                var ret = Call(m, self, args);
                if (!m.ReturnsVoid) Push(ret ?? VUnk.I);
                continue;
            }

            // --- その他: オペコード既定のスタック増減 ---
            for (int k = PopCount(op.StackBehaviourPop); k > 0; k--) Pop();
            for (int k = PushCount(op.StackBehaviourPush); k > 0; k--) Push(VUnk.I);
        }

        return res;

        Val NewObj(MethodRef m, Val[] args)
        {
            switch (m.DeclType)
            {
                case "MoveState" when args.Length == 3:
                {
                    var raw = (args[0] as VStr)?.S ?? "?";
                    var id = raw.EndsWith("_MOVE") ? raw[..^5] : raw;
                    return One(new Node { Id = id, Kind = "move", Move = MoveId(raw) });
                }
                case "RandomBranchState":
                    return One(new Node { Id = (args.ElementAtOrDefault(0) as VStr)?.S ?? "?", Kind = "random" });
                case "ConditionalBranchState":
                    return One(new Node { Id = (args.ElementAtOrDefault(0) as VStr)?.S ?? "?", Kind = "conditional" });
                case "MonsterMoveStateMachine":
                    if (args.Length == 2 && Tag(args[1]) is VStates init)
                    {
                        foreach (var c in init.C)
                            if (!res.Initial.Contains(c)) res.Initial.Add(c);
                    }
                    else
                    {
                        res.Warnings.Add("initial state unresolved");
                    }
                    return VUnk.I;
                default:
                    if (m.DeclType.StartsWith("Func`") && args.Length == 2 && args[1] is VFn fn) return new VDel(fn.Token);
                    return VUnk.I;
            }
        }

        Val One(Node n) { res.Nodes.Add(n); return new VStates([new Cand(n, null)]); }

        Val? Call(MethodRef m, Val? self, Val[] args)
        {
            if (self is VStates st)
            {
                switch (m.Name)
                {
                    case "set_FollowUpState" when args[0] is VStates nx:
                        foreach (var c in st.C)
                        {
                            // 条件付き代入（if/else の両腕）は候補を積み、無条件代入は上書きする
                            if (nx.C.All(t => t.When == null)) c.N.Next.Clear();
                            foreach (var t in nx.C) if (!c.N.Next.Contains(t)) c.N.Next.Add(t);
                        }
                        return null;
                    case "set_MustPerformOnceBeforeTransitioning":
                        foreach (var c in st.C) c.N.MustPerformOnce = args[0] is not VInt { N: 0 };
                        return null;
                    case "AddBranch" when m.Def != null && args.Length > 0 && args[0] is VStates bt:
                        foreach (var c in st.C) c.N.Branches.Add(RandomBranch(m, bt, args));
                        return null;
                    case "AddState" when args.Length == 2 && args[0] is VStates ct:
                        foreach (var c in st.C)
                            c.N.Branches.Add(new Branch
                            {
                                Target = ct.C[0].N,
                                ConditionHint = args[1] is VDel d ? LambdaHint(d.Token) : null,
                            });
                        return null;
                }
                if (m.Name is "AddBranch" or "AddState" or "set_FollowUpState")
                    res.Warnings.Add($"{m.Name}: unresolved argument");
                return VUnk.I;
            }

            if (self is VSelf)
            {
                if (m.Name.StartsWith("set_") && args.Length == 1 && args[0] is VStates) { props[m.Name[4..]] = args[0]; return null; }
                if (m.Name.StartsWith("get_") && args.Length == 0)
                    return props.TryGetValue(m.Name[4..], out var pv) ? Tag(pv) : new VExpr(m.Name[4..]);
                return VUnk.I;
            }
            if (self is VExpr se && args.Length == 0) return new VExpr(se.E + "." + Strip(m.Name));
            if (self == null && args.Length == 0) return new VExpr(Strip(m.Name));   // 例: AscensionHelper.IsDread 相当
            if (self == null && m.DeclType == "AscensionHelper") return new VExpr(m.Name + "(" + string.Join(",", args.Select(a => ExprOf(a) ?? "?")) + ")");
            return VUnk.I;
        }

        Branch RandomBranch(MethodRef m, VStates target, Val[] args)
        {
            var b = new Branch { Target = target.C[0].N, Repeat = "CanRepeatForever", Weight = 1f };
            // パラメーター名（state / cooldown / repeatType / maxRepeats / weight）でオーバーロードを判別する
            var md = mr.GetMethodDefinition(m.Def!.Value);
            var pn = md.GetParameters().Select(p => mr.GetParameter(p)).Where(p => p.SequenceNumber > 0)
                .OrderBy(p => p.SequenceNumber).Select(p => mr.GetString(p.Name)).ToArray();
            for (int i = 1; i < args.Length && i < pn.Length; i++)
            {
                switch (pn[i])
                {
                    case "cooldown": b.Cooldown = (args[i] as VInt)?.N ?? 0; break;
                    case "repeatType":
                        b.Repeat = args[i] is VInt { N: >= 0 and < 4 } rt ? RepeatNames[rt.N] : "?"; break;
                    case "maxRepeats":
                        b.Repeat = "CanRepeatXTimes"; b.MaxRepeats = (args[i] as VInt)?.N; break;
                    case "weight":
                        if (args[i] is VFlt f) b.Weight = f.F;
                        else if (args[i] is VDel d)
                        {
                            b.Weight = ConstFloatLambda(d.Token);
                            if (b.Weight == null) b.WeightHint = LambdaHint(d.Token);
                        }
                        else { b.Weight = null; b.WeightHint = "?"; }
                        break;
                    default: res.Warnings.Add($"AddBranch: unknown parameter {pn[i]}"); break;
                }
            }
            return b;
        }

        List<Ins>? LambdaBody(int token)
        {
            var m = names.Method(token);
            return m?.Def == null ? null : Body(pe, mr, m.Def.Value);
        }

        float? ConstFloatLambda(int token)
        {
            var b = LambdaBody(token);
            return b is [{ Op.Name: "ldc.r4" } a, { Op.Name: "ret" }] ? (float)a.Operand! : null;
        }

        // ラムダ本体が参照するメンバー名・定数・比較演算を並べた手がかり文字列（人が注記を書くための材料）
        string LambdaHint(int token)
        {
            var b = LambdaBody(token);
            if (b == null) return "?";
            var parts = new List<string>();
            foreach (var x in b)
            {
                var n = x.Op.Name ?? "";
                if (n is "call" or "callvirt" or "newobj")
                {
                    var m = names.Method((int)x.Operand!);
                    if (m == null) continue;
                    parts.Add(n == "newobj" ? "new " + m.DeclType : m.Name.StartsWith("get_") ? m.Name[4..] : m.Name.StartsWith("op_") ? m.Name[3..] : m.Name + "()");
                }
                else if (n is "ldfld" or "ldsfld" or "ldflda") parts.Add(names.Field((int)x.Operand!));
                else if (n == "ldstr") parts.Add("\"" + names.UserString((int)x.Operand!) + "\"");
                else if (n.StartsWith("ldc.i4")) parts.Add((x.Operand is int oi ? oi : n == "ldc.i4.m1" ? -1 : int.Parse(n[^1..])).ToString());
                else if (n is "ldc.r4") parts.Add(((float)x.Operand!).ToString(CultureInfo.InvariantCulture));
                else if (n is "ldc.r8") parts.Add(((double)x.Operand!).ToString(CultureInfo.InvariantCulture));
                else if (n is "ceq" or "cgt" or "clt" or "cgt.un" or "clt.un" or "not" or "neg" or "add" or "sub" or "mul" or "div" or "rem" or "and" or "or") parts.Add(n);
                else if (x.Op.FlowControl == FlowControl.Cond_Branch) parts.Add(n.Replace(".s", ""));
            }
            return string.Join(" ", parts);
        }
    }

    static int PopCount(StackBehaviour b) => b switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8
            or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Varpop => 0,
        _ => 3,
    };

    static int PushCount(StackBehaviour b) => b switch
    {
        StackBehaviour.Push0 or StackBehaviour.Varpush => 0,
        StackBehaviour.Push1_push1 => 2,
        _ => 1,
    };

    // ---------- 全モンスター → JSON ----------

    /// <summary>
    /// monster_move_graph.json の内容を組み立てる。idOf はクラス名 → モンスター id（対象外は null）。
    /// </summary>
    public static (string Json, int Count, List<string> Warnings) Build(PEReader pe, MetadataReader mr, string monsterNs,
        Func<string, string?> idOf)
    {
        var names = new Names(mr);
        var root = new JsonObject();
        var warnings = new List<string>();
        var entries = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);

        foreach (var th in mr.TypeDefinitions)
        {
            var td = mr.GetTypeDefinition(th);
            if (mr.GetString(td.Namespace) != monsterNs || !td.GetDeclaringType().IsNil) continue;
            var cls = mr.GetString(td.Name);
            var id = idOf(cls);
            if (id == null) continue;

            MethodDefinitionHandle? gen = null, bestiary = null;
            foreach (var mh in td.GetMethods())
            {
                var n = mr.GetString(mr.GetMethodDefinition(mh).Name);
                if (n == "GenerateMoveStateMachine") gen = mh;
                else if (n == "ShouldShowMoveInBestiary") bestiary = mh;
            }

            var o = new JsonObject();
            if (gen == null)
            {
                // ステートマシンを自前で持たない派生（例 DecimillipedeSegmentFront → DecimillipedeSegment）
                var baseId = td.BaseType.IsNil ? null : idOf(names.TypeName(td.BaseType));
                if (baseId == null) continue;
                o["inherits"] = baseId;
                entries[id] = o;
                continue;
            }

            var r = Analyze(pe, mr, names, gen.Value);
            foreach (var w in r.Warnings) warnings.Add($"{id}: {w}");

            // 到達できるノードだけを、生成順で出力する
            var known = r.Nodes.ToHashSet();
            var initial = new JsonArray();
            foreach (var c in r.Initial) initial.Add(CandJson(c));
            if (r.Initial.Count == 0) warnings.Add($"{id}: no initial state");
            o["initial"] = initial;

            var states = new JsonObject();
            foreach (var n in r.Nodes)
            {
                if (states.ContainsKey(n.Id)) { warnings.Add($"{id}: duplicate state id {n.Id}"); continue; }
                var s = new JsonObject { ["type"] = n.Kind };
                if (n.Kind == "move")
                {
                    s["move"] = n.Move;
                    if (n.Next.Count == 1 && n.Next[0].When == null) s["next"] = n.Next[0].N.Id;
                    else if (n.Next.Count > 0) s["next"] = new JsonArray(n.Next.Select(c => (JsonNode)CandJson(c)).ToArray());
                    if (n.MustPerformOnce) s["mustPerformOnce"] = true;
                }
                else
                {
                    var bs = new JsonArray();
                    foreach (var b in n.Branches)
                    {
                        var bj = new JsonObject { ["state"] = b.Target.Id };
                        if (n.Kind == "random")
                        {
                            if (b.Weight.HasValue) bj["weight"] = Math.Round((double)(decimal)b.Weight.Value, 4);
                            else bj["weightHint"] = b.WeightHint;
                            bj["repeat"] = b.Repeat;
                            if (b.MaxRepeats.HasValue) bj["maxRepeats"] = b.MaxRepeats.Value;
                            if (b.Cooldown > 0) bj["cooldown"] = b.Cooldown;
                        }
                        else if (b.ConditionHint != null) bj["conditionHint"] = b.ConditionHint;
                        bs.Add(bj);
                    }
                    if (n.Branches.Count == 0) warnings.Add($"{id}: branch state {n.Id} has no branches");
                    s["branches"] = bs;
                }
                states[n.Id] = s;
            }
            o["states"] = states;

            // ステートマシンの外からムーブを差し替える処理（HP 閾値・死亡時などのフェーズ移行）を持つか
            if (CallsAny(pe, mr, names, th, "SetMoveImmediate", "ForceCurrentState")) o["externalTransitions"] = true;

            if (bestiary != null && Body(pe, mr, bestiary.Value) is { } bb)
            {
                var strs = bb.Where(x => x.Op.Name == "ldstr").Select(x => names.UserString((int)x.Operand!)).ToList();
                bool eq = bb.Any(x => x.Op.Name is "call" or "callvirt" && names.Method((int)x.Operand!)?.Name == "op_Equality");
                bool ne = bb.Any(x => x.Op.Name is "call" or "callvirt" && names.Method((int)x.Operand!)?.Name == "op_Inequality");
                var all = r.Nodes.Where(n => n.Kind == "move").ToList();
                static string Norm(string raw) => raw.EndsWith("_MOVE") ? raw[..^5] : raw;
                // `id != "A" && id != "B"` → A, B を隠す ／ `id == "A"` → A 以外を隠す
                var hidden = ne && !eq ? strs.Select(Norm).ToList()
                    : eq && !ne ? all.Select(n => n.Id).Except(strs.Select(Norm)).ToList()
                    : null;
                if (hidden == null) warnings.Add($"{id}: ShouldShowMoveInBestiary not understood");
                else if (hidden.Count > 0) o["hiddenInBestiary"] = new JsonArray(hidden.Select(h => (JsonNode)h!).ToArray());
            }

            // 初手から辿れないステート。ステートマシンの外（スタン・復活・パワーなど）から設定されるか、未使用の残骸
            var reach = new HashSet<Node>();
            var todo = new Stack<Node>(r.Initial.Select(c => c.N));
            while (todo.Count > 0)
            {
                var n = todo.Pop();
                if (!reach.Add(n)) continue;
                foreach (var c in n.Next) todo.Push(c.N);
                foreach (var b in n.Branches) todo.Push(b.Target);
            }
            var unreachable = r.Nodes.Where(n => !reach.Contains(n)).Select(n => n.Id).Distinct().ToList();
            if (unreachable.Count > 0) o["unreachable"] = new JsonArray(unreachable.Select(u => (JsonNode)u!).ToArray());

            foreach (var n in r.Nodes.Where(n => n.Kind == "move" && n.Next.Count == 0))
                warnings.Add($"{id}: move {n.Id} has no follow-up");
            foreach (var c in r.Nodes.SelectMany(n => n.Next.Select(x => x.N).Concat(n.Branches.Select(b => b.Target))))
                if (!known.Contains(c)) warnings.Add($"{id}: reference to unknown state {c.Id}");

            entries[id] = o;
        }

        foreach (var (id, o) in entries) root[id] = o;
        var json = root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        return (json + "\n", entries.Count, warnings);
    }

    static JsonObject CandJson(Cand c)
    {
        var o = new JsonObject { ["state"] = c.N.Id };
        if (c.When != null) o["when"] = c.When;
        return o;
    }

    static bool CallsAny(PEReader pe, MetadataReader mr, Names names, TypeDefinitionHandle th, params string[] methodNames)
    {
        var td = mr.GetTypeDefinition(th);
        foreach (var mh in td.GetMethods())
            if (Body(pe, mr, mh) is { } b && b.Any(x => x.Op.Name is "call" or "callvirt"
                    && names.Method((int)x.Operand!) is { } m && methodNames.Contains(m.Name)))
                return true;
        foreach (var nt in td.GetNestedTypes())
            if (CallsAny(pe, mr, names, nt, methodNames)) return true;
        return false;
    }

    // ---------- 調査用: --find-callers <メンバー名の正規表現> ----------
    // 指定メンバー（メソッド / フィールド）を参照しているメソッドを「型::メソッド -> 参照先」で列挙する。

    public static void FindCallers(PEReader pe, MetadataReader mr, string memberPattern)
    {
        var names = new Names(mr);
        var rx = new Regex(memberPattern);
        foreach (var th in mr.TypeDefinitions)
        {
            var td = mr.GetTypeDefinition(th);
            var owner = mr.GetString(td.Name);
            for (var d = td.GetDeclaringType(); !d.IsNil; d = mr.GetTypeDefinition(d).GetDeclaringType())
                owner = mr.GetString(mr.GetTypeDefinition(d).Name) + "/" + owner;
            foreach (var mh in td.GetMethods())
            {
                if (Body(pe, mr, mh) is not { } body) continue;
                var hits = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var x in body)
                {
                    if (x.Operand is not int tok) continue;
                    string? target = x.Op.OperandType switch
                    {
                        OperandType.InlineMethod => names.Method(tok) is { } m ? $"{m.DeclType}::{m.Name}" : null,
                        OperandType.InlineField => names.Field(tok),
                        _ => null,
                    };
                    if (target != null && rx.IsMatch(target)) hits.Add(target);
                }
                if (hits.Count > 0)
                    Console.WriteLine($"{owner}::{mr.GetString(mr.GetMethodDefinition(mh).Name)} -> {string.Join(", ", hits)}");
            }
        }
    }

    // ---------- 調査用: --dump-il <型名> [メソッド名の正規表現] ----------

    public static void DumpIl(PEReader pe, MetadataReader mr, string typeName, string? methodPattern)
    {
        var names = new Names(mr);
        var rx = methodPattern == null ? null : new Regex(methodPattern);
        foreach (var th in mr.TypeDefinitions)
        {
            var td = mr.GetTypeDefinition(th);
            if (!td.GetDeclaringType().IsNil || mr.GetString(td.Name) != typeName) continue;
            DumpType(th, mr.GetString(td.Name));
        }

        void DumpType(TypeDefinitionHandle th, string label)
        {
            var td = mr.GetTypeDefinition(th);
            Console.WriteLine($"TYPE {label}");
            foreach (var mh in td.GetMethods())
            {
                var n = mr.GetString(mr.GetMethodDefinition(mh).Name);
                if (rx != null && !rx.IsMatch(n)) continue;
                var body = Body(pe, mr, mh);
                Console.WriteLine($"  --- {n}");
                if (body == null) continue;
                foreach (var x in body)
                {
                    var arg = x.Operand switch
                    {
                        null => "",
                        int[] t => "(" + string.Join(", ", t.Select(o => $"IL_{o:x4}")) + ")",
                        int v when x.Op.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget => $"IL_{v:x4}",
                        int v when x.Op.OperandType == OperandType.InlineString => "\"" + names.UserString(v) + "\"",
                        int v when x.Op.OperandType is OperandType.InlineMethod or OperandType.InlineField
                            or OperandType.InlineType or OperandType.InlineTok => names.Describe(v),
                        float f => f.ToString(CultureInfo.InvariantCulture),
                        double d => d.ToString(CultureInfo.InvariantCulture),
                        var v => v.ToString(),
                    };
                    Console.WriteLine($"    {x.Offset:x4} {x.Op.Name} {arg}");
                }
            }
            foreach (var nt in td.GetNestedTypes())
                DumpType(nt, label + "/" + mr.GetString(mr.GetTypeDefinition(nt).Name));
        }
    }
}
