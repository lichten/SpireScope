import Foundation

/// 行動パターンの分岐の選択肢 1 つ。
public struct MovePatternOption: Sendable, Equatable {
    /// 選択肢の技名（分岐先が分岐ならその要約）。
    public let name: String
    /// 乱数分岐の確率（例 `40%`）。重みが定数でない・条件分岐は nil。
    public let percent: String?
    /// 「連続不可」などの制限。
    public let tags: [String]
    /// 条件分岐の条件、または確率が変動する乱数分岐の補足。
    public let condition: String?
}

/// 行動パターンの 1 要素。`type` は move（技）／ref（既出の技・分岐へ戻る）／start（既出の技から始まる）／
/// loop（以降これを繰り返す）／end（以降の行動なし）／random（乱数分岐）／cond（条件分岐）。
public struct MovePatternItem: Sendable, Equatable {
    public let type: String
    public let name: String?
    public let intents: [String]
    public let once: Bool
    public let options: [MovePatternOption]
}

/// 行動パターンの 1 行。`kind` は initial／follow／special。
public struct MovePatternLine: Sendable, Equatable {
    public let kind: String
    public let label: String
    public let items: [MovePatternItem]
}

public struct MovePatternView: Sendable, Equatable {
    public let lines: [MovePatternLine]
    public let note: String?
    public let hasRandom: Bool
}

/// モンスターの行動パターン（monster_move_graph.json の遷移グラフ＋monster_move_patterns.json の手動注記）を
/// 表示用の「流れ」に並べ替える（StS2Shared/Services/MonsterMovePatternService.cs の移植。
/// 並べ方は C# 版・Web サイトの MovePattern.php と同一で、ゴールデンテストで C# 版と突き合わせる）。
public struct MovePatternDatabase: Sendable {
    struct Target: Sendable { let state: String; let when: String? }

    struct Branch: Sendable {
        let state: String
        let weight: Double?
        let weightHint: String?
        let `repeat`: String
        let maxRepeats: Int?
        let cooldown: Int
        let conditionHint: String?
    }

    struct State: Sendable {
        let type: String
        let move: String?
        let next: [Target]?
        let nextIsList: Bool
        let once: Bool
        let branches: [Branch]
    }

    struct Graph: Sendable {
        let initial: [Target]
        let states: [String: State]
        let unreachable: [String]
    }

    struct Notes: Sendable {
        var labels: [String: (en: String, ja: String)] = [:]
        var triggers: [String: (en: String, ja: String)] = [:]
        var ignore: [String] = []
        var patternEn = ""
        var patternJa = ""
    }

    let graphs: [String: Graph]
    let inherits: [String: String]
    let notes: [String: Notes]
    let combat: MonsterCombatDatabase

    public init(store: ResourceStore, combat: MonsterCombatDatabase) {
        self.combat = combat
        var graphs: [String: Graph] = [:]
        var inherits: [String: String] = [:]

        func targets(_ any: Any?) -> [Target] {
            (any as? [Any] ?? []).compactMap { $0 as? [String: Any] }
                .map { Target(state: $0["state"] as? String ?? "", when: $0["when"] as? String) }
        }
        func number(_ any: Any?) -> Double? {
            // JSONSerialization は true/false も NSNumber にするので Bool を除外する
            guard let n = any as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID() else { return nil }
            return n.doubleValue
        }

        if let data = store.versionedData("monster_move_graph.json"),
           let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            for (id, value) in obj {
                guard let o = value as? [String: Any] else { continue }
                if let parent = o["inherits"] as? String { inherits[id] = parent; continue }
                guard let ss = o["states"] as? [String: Any], !ss.isEmpty else { continue }
                var states: [String: State] = [:]
                for (sid, sv) in ss {
                    guard let s = sv as? [String: Any] else { continue }
                    var next: [Target]?
                    var nextIsList = false
                    if let single = s["next"] as? String {
                        next = [Target(state: single, when: nil)]
                    } else if s["next"] is [Any] {
                        next = targets(s["next"])
                        nextIsList = true
                    }
                    let branches = (s["branches"] as? [Any] ?? []).compactMap { $0 as? [String: Any] }.map { b in
                        Branch(state: b["state"] as? String ?? "",
                               weight: number(b["weight"]),
                               weightHint: b["weightHint"] as? String,
                               repeat: b["repeat"] as? String ?? "",
                               maxRepeats: number(b["maxRepeats"]).map { Int($0) },
                               cooldown: number(b["cooldown"]).map { Int($0) } ?? 0,
                               conditionHint: b["conditionHint"] as? String)
                    }
                    states[sid] = State(type: s["type"] as? String ?? "move", move: s["move"] as? String,
                                        next: next, nextIsList: nextIsList,
                                        once: s["mustPerformOnce"] as? Bool ?? false, branches: branches)
                }
                graphs[id] = Graph(initial: targets(o["initial"]), states: states,
                                   unreachable: o["unreachable"] as? [String] ?? [])
            }
        }
        self.graphs = graphs
        self.inherits = inherits

        var notes: [String: Notes] = [:]
        func pairs(_ any: Any?) -> [String: (en: String, ja: String)] {
            var d: [String: (en: String, ja: String)] = [:]
            for (k, v) in any as? [String: Any] ?? [:] {
                let p = v as? [String: Any]
                d[k] = (p?["en"] as? String ?? "", p?["ja"] as? String ?? "")
            }
            return d
        }
        if let data = store.unversionedData("monster_move_patterns.json"),
           let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            for (id, value) in obj {
                guard let o = value as? [String: Any] else { continue }
                notes[id] = Notes(labels: pairs(o["labels"]), triggers: pairs(o["triggers"]),
                                  ignore: o["ignore"] as? [String] ?? [],
                                  patternEn: o["patternEn"] as? String ?? "",
                                  patternJa: o["patternJa"] as? String ?? "")
            }
        }
        self.notes = notes
    }

    /// 指定言語の文言。無ければもう一方の言語。どちらも無ければ nil。
    static func pick(_ t: (en: String, ja: String), _ ja: Bool) -> String? {
        let s = ja ? (t.ja.isEmpty ? t.en : t.ja) : (t.en.isEmpty ? t.ja : t.en)
        return s.isEmpty ? nil : s
    }

    public func has(_ monsterId: String) -> Bool {
        graphs[monsterId] != nil || inherits[monsterId].map { graphs[$0] != nil } ?? false
    }

    /// モンスターの行動パターンを表示用の行に並べる。グラフが無ければ nil。
    public func build(_ monsterId: String, japanese ja: Bool = false) -> MovePatternView? {
        var owner = monsterId
        var found = graphs[owner]
        if found == nil, let parent = inherits[monsterId] {
            found = graphs[parent]
            owner = parent
        }
        guard let graph = found else { return nil }
        let states = graph.states
        // 注記はモンスター自身のもの。無ければ親（派生モンスター）のもの
        let notes = self.notes[monsterId] ?? self.notes[owner] ?? Notes()

        var intentsByMove: [String: [String]] = [:]
        for m in combat.get(monsterId)?.moves ?? [] where intentsByMove[m.id] == nil {
            intentsByMove[m.id] = m.intents
        }

        func label(_ raw: String?) -> String? {
            guard let raw, let l = notes.labels[raw] else { return nil }
            return Self.pick(l, ja)
        }
        func moveName(_ id: String) -> String {
            combat.moveName(monsterId, states[id]?.move ?? id, japanese: ja)
        }
        // 分岐ステートは「ランダム（A／B）」のように選択肢の技名で表す
        func name(_ id: String) -> String {
            guard let st = states[id], st.type != "move" else { return moveName(id) }
            var opts: [String] = []
            for b in st.branches {
                let t = states[b.state]
                let n = (t == nil || t!.type == "move") ? moveName(b.state) : (ja ? "ランダム" : "Random")
                if !opts.contains(n) { opts.append(n) }
            }
            let list = opts.prefix(3).joined(separator: ja ? "／" : " / ") + (opts.count > 3 ? "…" : "")
            let head = st.type == "random" ? (ja ? "ランダム" : "Random") : (ja ? "条件分岐" : "Conditional")
            return ja ? "\(head)（\(list)）" : "\(head) (\(list))"
        }

        var shown: Set<String> = []     // 行の中に出した技ステート
        var expanded: Set<String> = []  // 選択肢を展開済みの分岐ステート
        var queue: [String] = []        // 分岐の選択肢の先（あとで別の行にする）
        var hasRandom = false
        let condFallback = ja ? "条件付き" : "Conditional"

        func simple(_ type: String, _ name: String? = nil) -> MovePatternItem {
            MovePatternItem(type: type, name: name, intents: [], once: false, options: [])
        }

        func branchItem(_ id: String) -> MovePatternItem {
            let st = states[id]!
            var options: [MovePatternOption] = []
            if st.type == "random" {
                hasRandom = true
                let sum = st.branches.reduce(0.0) { $0 + ($1.weight ?? 0) }
                let numeric = st.branches.allSatisfy { $0.weight != nil } && sum > 0
                for b in st.branches {
                    var tags: [String] = []
                    if b.repeat == "CanRepeatXTimes", let n = b.maxRepeats {
                        tags.append(ja ? "連続\(n)回まで" : "up to \(n) in a row")
                    } else if b.repeat == "CannotRepeat" {
                        tags.append(ja ? "連続不可" : "no repeat")
                    } else if b.repeat == "UseOnlyOnce" {
                        tags.append(ja ? "戦闘中1回のみ" : "once per combat")
                    }
                    if b.cooldown > 0 {
                        tags.append(ja ? "使用後\(b.cooldown)手は選ばれない" : "\(b.cooldown)-move cooldown")
                    }
                    let pct = numeric
                        ? "\(Int((100 * b.weight! / sum).rounded(.toNearestOrAwayFromZero)))%" : nil
                    let cond = b.weightHint != nil
                        ? (label(b.weightHint) ?? (ja ? "確率は状況で変動" : "Chance varies")) : nil
                    options.append(MovePatternOption(name: name(b.state), percent: pct, tags: tags, condition: cond))
                    queue.append(b.state)
                }
                return MovePatternItem(type: "random", name: nil, intents: [], once: false, options: options)
            }
            for b in st.branches {
                options.append(MovePatternOption(name: name(b.state), percent: nil, tags: [],
                                                 condition: label(b.conditionHint) ?? condFallback))
                queue.append(b.state)
            }
            return MovePatternItem(type: "cond", name: nil, intents: [], once: false, options: options)
        }

        // start から next を辿って 1 行ぶんの要素を作る
        func chain(_ start: String) -> [MovePatternItem] {
            var items: [MovePatternItem] = []
            var cur = start
            for _ in 0..<64 {
                guard let st = states[cur] else { break }
                if st.type != "move" {
                    if expanded.contains(cur) {
                        items.append(simple("ref", name(cur)))
                    } else {
                        expanded.insert(cur)
                        items.append(branchItem(cur))
                    }
                    break
                }
                if shown.contains(cur) {
                    // 行の先頭がすでに出した技 = 「その技から始まり、以降は同じ流れ」
                    items.append(simple(items.isEmpty ? "start" : "ref", name(cur)))
                    break
                }
                shown.insert(cur)
                items.append(MovePatternItem(type: "move", name: name(cur),
                                             intents: intentsByMove[st.move ?? cur] ?? [],
                                             once: st.once, options: []))
                guard let next = st.next else {
                    items.append(simple("end"))
                    break
                }
                if st.nextIsList {
                    // 条件付きの次ステート
                    var options: [MovePatternOption] = []
                    for c in next {
                        options.append(MovePatternOption(name: name(c.state), percent: nil, tags: [],
                                                         condition: label(c.when) ?? condFallback))
                        queue.append(c.state)
                    }
                    items.append(MovePatternItem(type: "cond", name: nil, intents: [], once: false, options: options))
                    break
                }
                let n = next[0].state
                if n == cur {
                    items.append(simple("loop"))
                    break
                }
                cur = n
            }
            return items
        }

        var lines: [MovePatternLine] = []

        func followLabel(_ id: String) -> String {
            states[id]!.type == "move" ? (ja ? "「\(name(id))」の後" : "After \(name(id))") : name(id)
        }
        // 分岐の選択肢の先（まだ出していないもの）
        func drainQueue() {
            var i = 0
            while i < queue.count {
                let id = queue[i]
                i += 1
                if shown.contains(id) || expanded.contains(id) || states[id] == nil { continue }
                let l = followLabel(id)
                lines.append(MovePatternLine(kind: "follow", label: l, items: chain(id)))
            }
        }

        // 初手
        for c in graph.initial {
            let opening = ja ? "初手" : "Opening"
            let l: String
            if let when = c.when {
                let cond = label(when) ?? condFallback
                l = ja ? "\(opening)（\(cond)）" : "\(opening) (\(cond))"
            } else {
                l = opening
            }
            lines.append(MovePatternLine(kind: "initial", label: l, items: chain(c.state)))
        }
        drainQueue()

        // 初手から辿れないステート（スタン・復活など）。他の辿れないステートから指されていないものを起点にする
        let unreachable = graph.unreachable.filter { !notes.ignore.contains($0) && states[$0] != nil }
        var targeted: Set<String> = []
        for u in unreachable {
            let st = states[u]!
            for t in st.next ?? [] where t.state != u { targeted.insert(t.state) }
            for b in st.branches { targeted.insert(b.state) }
        }
        for u in unreachable.filter({ !targeted.contains($0) }) + unreachable.filter({ targeted.contains($0) }) {
            if shown.contains(u) || expanded.contains(u) { continue }
            let trigger = notes.triggers[u].flatMap { Self.pick($0, ja) }
            lines.append(MovePatternLine(kind: "special", label: trigger ?? (ja ? "特殊な状況" : "Special"),
                                         items: chain(u)))
            drainQueue()
        }

        return MovePatternView(lines: lines, note: Self.pick((notes.patternEn, notes.patternJa), ja),
                               hasRandom: hasRandom)
    }
}
