import Foundation

/// モンスターの戦闘データ（StS2Shared/Services/MonsterCombatService.cs の移植）。
/// HP・ムーブ・インテント種別・ダメージ/ブロック値・開始パワーと、技名/インテント名/パワー名の解決。
public struct MonsterMovePower: Sendable, Equatable {
    public let id: String
    public let value: Int?
    public let valueAsc: Int?
}

public struct MonsterMove: Sendable, Equatable {
    public let id: String
    public let intents: [String]
    public let damage: Int?
    public let damageAsc: Int?
    public let hits: Int?
    public let block: Int?
    public let blockAsc: Int?
    public let powers: [MonsterMovePower]
}

public struct MonsterHp: Sendable, Equatable {
    public let min: Int?
    public let max: Int?
    public let minAsc: Int?
    public let maxAsc: Int?
}

public struct MonsterCombat: Sendable {
    public let id: String
    public let hp: MonsterHp?
    public let startingPowers: [String]
    public let moves: [MonsterMove]
}

public struct MonsterCombatDatabase: Sendable {
    let combat: [String: MonsterCombat]
    /// ステートマシンを持たない派生モンスター → 親 id（monster_move_graph.json の `inherits`）。
    let parents: [String: String]
    /// ゲームのローカライズに技名が無いムーブの手動名（`{monster}.{MOVE}` → (en, ja)）。
    let manualMoveNames: [String: (en: String, ja: String)]
    let engMoves: [String: String]
    let jpnMoves: [String: String]
    let engIntents: [String: String]
    let jpnIntents: [String: String]
    let engPowers: [String: String]
    let jpnPowers: [String: String]

    public init(store: ResourceStore) {
        var c: [String: MonsterCombat] = [:]
        if let data = store.versionedData("monster_combat.json"),
           let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            for (id, value) in obj {
                guard let o = value as? [String: Any] else { continue }
                var hp: MonsterHp?
                if let h = o["hp"] as? [String: Any] {
                    hp = MonsterHp(min: h["min"] as? Int, max: h["max"] as? Int,
                                   minAsc: h["minAsc"] as? Int, maxAsc: h["maxAsc"] as? Int)
                }
                let moves = (o["moves"] as? [[String: Any]] ?? []).compactMap { m -> MonsterMove? in
                    guard let mid = m["id"] as? String else { return nil }
                    let powers = (m["powers"] as? [[String: Any]] ?? []).compactMap { p -> MonsterMovePower? in
                        guard let pid = p["id"] as? String else { return nil }
                        return MonsterMovePower(id: pid, value: p["value"] as? Int, valueAsc: p["valueAsc"] as? Int)
                    }
                    return MonsterMove(
                        id: mid, intents: m["intents"] as? [String] ?? [],
                        damage: m["damage"] as? Int, damageAsc: m["damageAsc"] as? Int, hits: m["hits"] as? Int,
                        block: m["block"] as? Int, blockAsc: m["blockAsc"] as? Int, powers: powers)
                }
                c[id] = MonsterCombat(id: id, hp: hp,
                                      startingPowers: o["startingPowers"] as? [String] ?? [], moves: moves)
            }
        }
        combat = c

        var par: [String: String] = [:]
        if let data = store.versionedData("monster_move_graph.json"),
           let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            for (id, value) in obj {
                if let p = (value as? [String: Any])?["inherits"] as? String { par[id] = p }
            }
        }
        parents = par

        engMoves = CardDatabase.loadStringDict(store, "localization/eng/monsters.json")
        jpnMoves = CardDatabase.loadStringDict(store, "localization/jpn/monsters.json")

        // 値は独自訳の {ja,en} か、公式訳が別キーにある場合の {"loc": "FOGMOG.moves.SWIPE"}
        // （monsters.json の `{loc}.title` を引く。公式テキストを写さないため）。
        var manual: [String: (en: String, ja: String)] = [:]
        if let data = store.unversionedData("monster_move_patterns.json"),
           let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            for (id, value) in obj {
                guard let names = (value as? [String: Any])?["moveNames"] as? [String: Any] else { continue }
                for (mid, nv) in names {
                    let n = nv as? [String: Any]
                    if let key = n?["loc"] as? String {
                        manual["\(id).\(mid)"] = (engMoves["\(key).title"] ?? "", jpnMoves["\(key).title"] ?? "")
                    } else {
                        manual["\(id).\(mid)"] = (n?["en"] as? String ?? "", n?["ja"] as? String ?? "")
                    }
                }
            }
        }
        manualMoveNames = manual

        engIntents = CardDatabase.loadStringDict(store, "localization/eng/intents.json")
        jpnIntents = CardDatabase.loadStringDict(store, "localization/jpn/intents.json")
        engPowers = CardDatabase.loadStringDict(store, "localization/eng/powers.json")
        jpnPowers = CardDatabase.loadStringDict(store, "localization/jpn/powers.json")
    }

    public var allIds: [String] { Array(combat.keys) }

    /// 派生モンスターの親 id（例 mysterious_knight → flail_knight）。無ければ nil。
    public func parent(_ monsterId: String) -> String? { parents[monsterId] }

    /// 戦闘データ。派生モンスターは技一覧が空なので親の技一覧で補う（HP・開始パワーは自身のもの）。
    public func get(_ monsterId: String) -> MonsterCombat? {
        guard let c = combat[monsterId] else { return nil }
        if c.moves.isEmpty, let p = parents[monsterId], let pc = combat[p] {
            return MonsterCombat(id: c.id, hp: c.hp, startingPowers: c.startingPowers, moves: pc.moves)
        }
        return c
    }

    /// ムーブの表示名。monsters.json の `{MONSTER}.moves.{MOVE}.title`、無ければ手動名、派生モンスターは親の名前。
    public func moveName(_ monsterId: String, _ moveId: String, japanese: Bool = false) -> String {
        let dict = japanese ? jpnMoves : engMoves
        if let v = dict["\(monsterId.uppercased()).moves.\(moveId).title"], !v.isEmpty { return v }
        if let m = manualMoveNames["\(monsterId).\(moveId)"] {
            let manual = japanese ? m.ja : m.en
            if !manual.isEmpty { return manual }
        }
        if let p = parents[monsterId], p != monsterId {
            return moveName(p, moveId, japanese: japanese)
        }
        return EncounterDatabase.toTitleCase(moveId)
    }

    /// インテント種別の表示名。intents.json の `{CATEGORY}.title`。
    public func intentLabel(_ category: String, japanese: Bool = false) -> String {
        let dict = japanese ? jpnIntents : engIntents
        if let v = dict["\(category).title"], !v.isEmpty { return v }
        return EncounterDatabase.toTitleCase(category)
    }

    /// パワーの表示名。powers.json の `{POWER}.title`。
    public func powerName(_ powerId: String, japanese: Bool = false) -> String {
        let dict = japanese ? jpnPowers : engPowers
        if let v = dict["\(powerId).title"], !v.isEmpty { return v }
        let stripped = powerId.hasSuffix("_POWER") ? String(powerId.dropLast(6)) : powerId
        return EncounterDatabase.toTitleCase(stripped)
    }
}
