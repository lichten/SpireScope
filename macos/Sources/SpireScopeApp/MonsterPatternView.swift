import SwiftUI
import SpireScopeCore

/// 敵情報の展開部: エンカウンターのモンスターごとに HP・開始パワー・技・行動パターンを出す。
/// 同じモンスターが複数体いる編成（例 血族の信者 ×2）は 1 回だけ出す。
struct EncounterDetailView: View {
    @Environment(AppModel.self) private var model
    let encId: String

    private var monsterIds: [String] {
        var seen: Set<String> = []
        return (model.monsterDb.encounterMonsterDirs(CardDatabase.rawId(encId)) ?? [])
            .filter { seen.insert($0).inserted }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if monsterIds.isEmpty {
                Text(model.japanese ? "モンスター情報がありません。" : "No monster data.")
                    .font(.callout).foregroundStyle(.secondary)
            }
            ForEach(monsterIds, id: \.self) { MonsterDetailView(monsterId: $0) }
        }
    }
}

struct MonsterDetailView: View {
    @Environment(AppModel.self) private var model
    let monsterId: String

    private var ja: Bool { model.japanese }

    var body: some View {
        let combat = model.monsterCombat.get(monsterId)
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                if let image = ImageCache.image(at: model.assets.monsterImageURL(monsterId)) {
                    Image(nsImage: image).resizable().aspectRatio(contentMode: .fit).frame(width: 36, height: 36)
                }
                Text(model.monsterDb.monsterOrCreate(monsterId).label(japanese: ja)).font(.headline)
                if let hp = combat?.hp, let text = hpText(hp) {
                    Text(text).font(.callout).foregroundStyle(.secondary)
                }
            }

            if let powers = combat?.startingPowers, !powers.isEmpty {
                FlowLayout(spacing: 4) {
                    Text(ja ? "開始時" : "Starts with").font(.caption).foregroundStyle(.secondary)
                    ForEach(powers, id: \.self) { p in
                        TagChip(text: model.monsterCombat.powerName(p, japanese: ja), color: .orange)
                    }
                }
            }

            if let moves = combat?.moves, !moves.isEmpty {
                VStack(alignment: .leading, spacing: 3) {
                    ForEach(moves, id: \.id) { moveRow($0) }
                }
            }

            if let pattern = model.movePatterns.build(monsterId, japanese: ja), !pattern.lines.isEmpty {
                MovePatternLinesView(pattern: pattern)
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 8).fill(Color(nsColor: .controlBackgroundColor)))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color.gray.opacity(0.25)))
    }

    private func hpText(_ hp: MonsterHp) -> String? {
        func range(_ lo: Int?, _ hi: Int?) -> String? {
            guard let lo else { return nil }
            if let hi, hi != lo { return ja ? "\(lo)〜\(hi)" : "\(lo)–\(hi)" }
            return "\(lo)"
        }
        guard let base = range(hp.min, hp.max) else { return nil }
        if let asc = range(hp.minAsc, hp.maxAsc), asc != base { return "HP \(base)" + ascText(asc) }
        return "HP \(base)"
    }

    /// 技 1 行: 名前・インテント・ダメージ×回数・ブロック・付与パワー。
    private func moveRow(_ m: MonsterMove) -> some View {
        FlowLayout(spacing: 5) {
            Text(model.monsterCombat.moveName(monsterId, m.id, japanese: ja)).font(.callout.bold())
            ForEach(m.intents, id: \.self) { IntentBadge(intent: $0) }
            if let dmg = m.damage {
                Text(valueText(ja ? "ダメージ" : "Damage", dmg, m.damageAsc)
                     + ((m.hits ?? 1) > 1 ? " ×\(m.hits!)" : ""))
                    .font(.callout).foregroundStyle(.red)
            }
            if let block = m.block {
                Text(valueText(ja ? "ブロック" : "Block", block, m.blockAsc))
                    .font(.callout).foregroundStyle(.blue)
            }
            ForEach(m.powers, id: \.id) { p in
                Text(powerText(p)).font(.callout).foregroundStyle(.orange)
            }
        }
    }

    /// アセンション時の値の併記（日本語は全角括弧）。
    private func ascText(_ asc: String) -> String { ja ? "（A+: \(asc)）" : " (A+: \(asc))" }

    private func valueText(_ label: String, _ value: Int, _ asc: Int?) -> String {
        if let asc, asc != value { return "\(label) \(value)" + ascText("\(asc)") }
        return "\(label) \(value)"
    }

    private func powerText(_ p: MonsterMovePower) -> String {
        let name = model.monsterCombat.powerName(p.id, japanese: ja)
        guard let v = p.value else { return name }
        if let a = p.valueAsc, a != v { return "\(name) +\(v)" + ascText("\(a)") }
        return "\(name) +\(v)"
    }
}

/// 行動パターンの行（初手・分岐の先・特殊な状況）を並べる。
struct MovePatternLinesView: View {
    @Environment(AppModel.self) private var model
    let pattern: MovePatternView

    private var ja: Bool { model.japanese }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(ja ? "行動パターン" : "Move pattern").font(.callout.bold()).padding(.top, 4)
            ForEach(Array(pattern.lines.enumerated()), id: \.offset) { _, line in
                Divider()
                VStack(alignment: .leading, spacing: 4) {
                    Text(line.label)
                        .font(.caption.bold())
                        .foregroundStyle(line.kind == "initial" ? Color.orange
                                         : line.kind == "special" ? Color.red : Color.secondary)
                    FlowLayout(spacing: 5) {
                        ForEach(Array(line.items.enumerated()), id: \.offset) { index, item in
                            if index > 0 { Text("→").foregroundStyle(.secondary) }
                            itemView(item)
                        }
                    }
                }
            }
            if let note = pattern.note {
                Text(note).font(.callout).padding(.top, 2).fixedSize(horizontal: false, vertical: true)
            }
            if pattern.hasRandom {
                Text(ja ? "％は選択肢の重み。「連続不可」などで選べない技があるときは、残りの技の重みで選ばれる。"
                        : "Percentages are branch weights. When a move is unavailable (e.g. no repeat), the rest are rolled by their weights.")
                    .font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder
    private func itemView(_ item: MovePatternItem) -> some View {
        switch item.type {
        case "move":
            HStack(spacing: 4) {
                Text(item.name ?? "").font(.callout.bold())
                ForEach(item.intents, id: \.self) { IntentBadge(intent: $0) }
                if item.once { TagChip(text: ja ? "必ず1回行う" : "always once", color: .secondary) }
            }
            .fixedSize()
            .padding(.horizontal, 8).padding(.vertical, 3)
            .background(RoundedRectangle(cornerRadius: 6).fill(Color.gray.opacity(0.12)))
            .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.gray.opacity(0.3)))
        case "ref":
            refChip(ja ? "↩ \(item.name ?? "") へ" : "↩ back to \(item.name ?? "")")
        case "start":
            refChip(ja ? "\(item.name ?? "") から始まる（以降は上と同じ流れ）"
                       : "Starts at \(item.name ?? "") (then as above)")
        case "loop":
            refChip(ja ? "↻ 以降これを繰り返す" : "↻ repeats from here on")
        case "end":
            refChip(ja ? "以降の行動なし" : "no further moves")
        default:
            branchBox(item)
        }
    }

    private func refChip(_ text: String) -> some View {
        Text(text)
            .font(.caption).foregroundStyle(.secondary)
            .padding(.horizontal, 8).padding(.vertical, 3)
            .overlay(RoundedRectangle(cornerRadius: 6)
                .stroke(Color.gray.opacity(0.4), style: StrokeStyle(lineWidth: 1, dash: [3, 2])))
    }

    /// 乱数分岐／条件分岐の選択肢を枠で囲んで並べる。
    private func branchBox(_ item: MovePatternItem) -> some View {
        let random = item.type == "random"
        return VStack(alignment: .leading, spacing: 3) {
            Text(random ? (ja ? "ランダム" : "Random") : (ja ? "条件で分岐" : "Depends on"))
                .font(.caption2.bold()).foregroundStyle(.orange)
            ForEach(Array(item.options.enumerated()), id: \.offset) { _, o in
                FlowLayout(spacing: 4) {
                    if let pct = o.percent {
                        Text(pct).font(.callout.bold().monospacedDigit()).foregroundStyle(.orange)
                    }
                    if !random, let cond = o.condition {
                        Text(cond).font(.caption)
                        Text("→").foregroundStyle(.secondary)
                    }
                    Text(o.name).font(.callout.bold())
                    ForEach(o.tags, id: \.self) { TagChip(text: $0, color: .secondary) }
                    if random, let cond = o.condition {
                        Text(cond).font(.caption)
                    }
                }
            }
        }
        .padding(.horizontal, 8).padding(.vertical, 5)
        .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.orange.opacity(0.7)))
    }
}

/// インテント種別のバッジ（攻撃的＝赤、守備的＝青、強化系＝橙、その他＝紫）。
struct IntentBadge: View {
    @Environment(AppModel.self) private var model
    let intent: String

    private var color: Color {
        switch intent {
        case "ATTACK": .red
        case "DEFEND": .blue
        case "BUFF", "SUMMON", "HEAL": .orange
        default: .purple
        }
    }

    var body: some View {
        TagChip(text: model.monsterCombat.intentLabel(intent, japanese: model.japanese), color: color)
    }
}

struct TagChip: View {
    let text: String
    let color: Color

    var body: some View {
        Text(text)
            .font(.caption2)
            .foregroundStyle(color)
            .lineLimit(1)
            .fixedSize()
            .padding(.horizontal, 6).padding(.vertical, 1)
            .overlay(Capsule().stroke(color.opacity(0.6)))
    }
}

/// 子ビューを左から並べ、幅に収まらなければ折り返すレイアウト。
struct FlowLayout: Layout {
    var spacing: CGFloat = 6
    var lineSpacing: CGFloat = 4

    private func arrange(_ subviews: Subviews, width: CGFloat) -> (size: CGSize, frames: [CGRect]) {
        var frames: [CGRect] = []
        var x: CGFloat = 0, y: CGFloat = 0, lineHeight: CGFloat = 0, maxX: CGFloat = 0
        for sub in subviews {
            // 幅に収まらない子（長い文など）は行幅いっぱいで折り返させる
            var size = sub.sizeThatFits(.unspecified)
            if size.width > width { size = sub.sizeThatFits(ProposedViewSize(width: width, height: nil)) }
            if x > 0, x + size.width > width {
                x = 0
                y += lineHeight + lineSpacing
                lineHeight = 0
            }
            frames.append(CGRect(origin: CGPoint(x: x, y: y), size: size))
            x += size.width + spacing
            maxX = max(maxX, x - spacing)
            lineHeight = max(lineHeight, size.height)
        }
        return (CGSize(width: maxX, height: y + lineHeight), frames)
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        arrange(subviews, width: proposal.width ?? .infinity).size
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        let result = arrange(subviews, width: bounds.width)
        // 行内は中央揃え（チップと矢印の高さ差を吸収）
        var rows: [CGFloat: CGFloat] = [:]
        for f in result.frames { rows[f.minY] = max(rows[f.minY] ?? 0, f.height) }
        for (sub, frame) in zip(subviews, result.frames) {
            let dy = ((rows[frame.minY] ?? frame.height) - frame.height) / 2
            sub.place(at: CGPoint(x: bounds.minX + frame.minX, y: bounds.minY + frame.minY + dy),
                      proposal: ProposedViewSize(frame.size))
        }
    }
}
