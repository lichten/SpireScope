using System.Drawing.Drawing2D;
using StS2Shared.Services;
using SpireScope.Services;

namespace SpireScope.Rendering;

/// <summary>
/// 敵情報の展開部（モンスターごとの HP・開始パワー・技・行動パターン）を GDI+ で描く。
/// <see cref="Render"/> は <c>draw=false</c> で高さの計測だけ、<c>draw=true</c> で同じ配置のまま描画する
/// （計測と描画でレイアウトがずれないよう、1 本のコードパスを共有する）。
/// 表示内容は Mac 版 <c>MonsterPatternView.swift</c>・Web サイトの行動パターンと同じ。
/// </summary>
static class MonsterPatternRenderer
{
    const int CardPad = 8, CardGap = 8, Gap = 5, LineGap = 4, ChipPadX = 6, ChipPadY = 2;

    static readonly Color Red = Color.FromArgb(200, 50, 50), Blue = Color.FromArgb(40, 100, 200),
        Orange = Color.FromArgb(200, 120, 0), Purple = Color.FromArgb(130, 70, 180), Gray = Color.FromArgb(110, 110, 110);

    static Color IntentColor(string intent) => intent switch
    {
        "ATTACK" => Red,
        "DEFEND" => Blue,
        "BUFF" or "SUMMON" or "HEAL" => Orange,
        _ => Purple,
    };

    /// <summary>左から並べて幅に収まらなければ折り返す配置カーソル。</summary>
    sealed class Flow(Graphics g, int left, int top, int right, bool draw)
    {
        public readonly Graphics G = g;
        public readonly bool Draw = draw;
        public readonly int Left = left, Right = right;
        public int X = left, Y = top, LineH;

        public int Bottom => Y + LineH;

        public void NewLine(int extra = 0)
        {
            if (X == Left && LineH == 0) { Y += extra; return; }
            Y += LineH + LineGap + extra;
            X = Left;
            LineH = 0;
        }

        /// <summary>幅 w・高さ h の要素の置き場所を確保する（収まらなければ折り返す）。</summary>
        public Rectangle Place(int w, int h)
        {
            if (X > Left && X + w > Right) NewLine();
            var r = new Rectangle(X, Y, w, h);
            X += w + Gap;
            LineH = Math.Max(LineH, h);
            return r;
        }

        public static Size Measure(Graphics g, string text, Font font, int maxWidth = int.MaxValue)
        {
            var s = g.MeasureString(text, font, maxWidth, StringFormat.GenericTypographic);
            return new Size((int)Math.Ceiling(s.Width) + 2, (int)Math.Ceiling(s.Height));
        }

        /// <summary>テキスト。行幅より長ければ行幅いっぱいで折り返す。</summary>
        public void Text(string text, Font font, Color color)
        {
            int avail = Math.Max(40, Right - Left);
            var size = Measure(G, text, font);
            if (size.Width > avail) size = Measure(G, text, font, avail);
            var r = Place(Math.Min(size.Width, avail), size.Height);
            if (!Draw) return;
            using var b = new SolidBrush(color);
            G.DrawString(text, font, b, new RectangleF(r.X, r.Y, r.Width + 2, r.Height + 2), StringFormat.GenericTypographic);
        }

        /// <summary>枠線だけのカプセル（インテント・制限タグ）。</summary>
        public void Tag(string text, Font font, Color color)
        {
            var size = Measure(G, text, font);
            var r = Place(size.Width + 2 * ChipPadX, size.Height + 2);
            if (Draw) DrawTag(G, r, text, font, color);
        }
    }

    static void DrawTag(Graphics g, Rectangle r, string text, Font font, Color color)
    {
        using var pen = new Pen(Color.FromArgb(160, color));
        using var path = Rounded(r, r.Height / 2);
        g.DrawPath(pen, path);
        using var b = new SolidBrush(color);
        g.DrawString(text, font, b, new PointF(r.X + ChipPadX, r.Y + 1), StringFormat.GenericTypographic);
    }

    static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    sealed class Fonts : IDisposable
    {
        public readonly Font Title = new("Segoe UI", 9.5f, FontStyle.Bold);
        public readonly Font Body = new("Segoe UI", 9f);
        public readonly Font Bold = new("Segoe UI", 9f, FontStyle.Bold);
        public readonly Font Small = new("Segoe UI", 8f);
        public readonly Font SmallBold = new("Segoe UI", 8f, FontStyle.Bold);

        public void Dispose()
        {
            Title.Dispose(); Body.Dispose(); Bold.Dispose(); Small.Dispose(); SmallBold.Dispose();
        }
    }

    /// <summary>
    /// エンカウンターの展開部を <paramref name="area"/> の左上から描き、使った高さを返す
    /// （<paramref name="area"/> の Height は見ない）。同じモンスターが複数体いる編成は 1 回だけ出す。
    /// </summary>
    public static int Render(Graphics g, string encId, Rectangle area, bool ja, bool draw)
    {
        using var fonts = new Fonts();
        var dirs = (MonsterDatabaseService.GetEncounterMonsterDirs(encId) ?? []).Distinct().ToList();
        int y = area.Y;
        if (dirs.Count == 0)
        {
            var f = new Flow(g, area.X, y, area.Right, draw);
            f.Text(ja ? "モンスター情報がありません。" : "No monster data.", fonts.Body, Gray);
            return f.Bottom - area.Y + CardGap;
        }
        foreach (var dir in dirs)
        {
            // カード: まず計測して枠を描き、その上に中身を描く
            int innerLeft = area.X + CardPad, innerRight = area.Right - CardPad;
            int h = RenderMonster(g, dir, innerLeft, y + CardPad, innerRight, ja, fonts, draw: false) + 2 * CardPad;
            if (draw)
            {
                var card = new Rectangle(area.X, y, area.Width - 1, h);
                using var path = Rounded(card, 6);
                using var fill = new SolidBrush(Color.White);
                using var pen = new Pen(Color.FromArgb(70, 0, 0, 0));
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
                RenderMonster(g, dir, innerLeft, y + CardPad, innerRight, ja, fonts, draw: true);
            }
            y += h + CardGap;
        }
        return y - area.Y;
    }

    static string AscText(bool ja, string asc) => ja ? $"（A+: {asc}）" : $" (A+: {asc})";

    static string? HpText(MonsterHp hp, bool ja)
    {
        string? Range(int? lo, int? hi) =>
            lo is null ? null : hi is not null && hi != lo ? (ja ? $"{lo}〜{hi}" : $"{lo}–{hi}") : $"{lo}";
        var b = Range(hp.Min, hp.Max);
        if (b is null) return null;
        var a = Range(hp.MinAsc, hp.MaxAsc);
        return a is not null && a != b ? $"HP {b}{AscText(ja, a)}" : $"HP {b}";
    }

    static string ValueText(string label, int value, int? asc, bool ja) =>
        asc is not null && asc != value ? $"{label} {value}{AscText(ja, asc.Value.ToString())}" : $"{label} {value}";

    /// <summary>モンスター 1 体ぶんを描き、使った高さを返す。</summary>
    static int RenderMonster(Graphics g, string dir, int left, int top, int right, bool ja, Fonts fonts, bool draw)
    {
        var combat = MonsterCombatService.Get(dir);
        var f = new Flow(g, left, top, right, draw);

        // 見出し: 画像・名前・HP
        const int Icon = 32;
        var img = MonsterImageService.GetMonsterPng(dir);
        if (img is not null)
        {
            var r = f.Place(Icon, Icon);
            if (draw)
            {
                double scale = Math.Min((double)Icon / img.Width, (double)Icon / img.Height);
                int iw = Math.Max(1, (int)Math.Round(img.Width * scale)), ih = Math.Max(1, (int)Math.Round(img.Height * scale));
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, new Rectangle(r.X + (Icon - iw) / 2, r.Y + (Icon - ih) / 2, iw, ih));
                g.InterpolationMode = old;
            }
        }
        var def = MonsterDatabaseService.GetOrCreate(dir);
        f.Text(ja ? def.JaLabel : def.EnLabel, fonts.Title, SystemColors.ControlText);
        if (combat?.Hp is { } hp && HpText(hp, ja) is { } hpText) f.Text(hpText, fonts.Body, Gray);
        f.NewLine(2);

        // 開始時パワー
        if (combat is { StartingPowers.Count: > 0 })
        {
            f.Text(ja ? "開始時" : "Starts with", fonts.Small, Gray);
            foreach (var p in combat.StartingPowers)
                f.Tag(MonsterCombatService.GetPowerName(p, ja), fonts.Small, Orange);
            f.NewLine(2);
        }

        // 技一覧
        foreach (var m in combat?.Moves ?? [])
        {
            f.Text(MonsterCombatService.GetMoveName(dir, m.Id, ja), fonts.Bold, SystemColors.ControlText);
            foreach (var it in m.Intents)
                f.Tag(MonsterCombatService.GetIntentLabel(it, ja), fonts.Small, IntentColor(it));
            if (m.Damage is { } dmg)
                f.Text(ValueText(ja ? "ダメージ" : "Damage", dmg, m.DamageAsc, ja) + ((m.Hits ?? 1) > 1 ? $" ×{m.Hits}" : ""), fonts.Body, Red);
            if (m.Block is { } block)
                f.Text(ValueText(ja ? "ブロック" : "Block", block, m.BlockAsc, ja), fonts.Body, Blue);
            foreach (var p in m.Powers)
            {
                var name = MonsterCombatService.GetPowerName(p.Id, ja);
                var text = p.Value is not { } v ? name
                    : p.ValueAsc is { } a && a != v ? $"{name} +{v}{AscText(ja, a.ToString())}" : $"{name} +{v}";
                f.Text(text, fonts.Body, Orange);
            }
            f.NewLine();
        }

        // 行動パターン
        if (MonsterMovePatternService.Build(dir, ja) is { Lines.Count: > 0 } pattern)
        {
            f.NewLine(4);
            f.Text(ja ? "行動パターン" : "Move pattern", fonts.Bold, SystemColors.ControlText);
            f.NewLine();
            foreach (var line in pattern.Lines)
            {
                if (draw)
                {
                    using var sep = new Pen(Color.FromArgb(45, 0, 0, 0));
                    g.DrawLine(sep, left, f.Y, right, f.Y);
                }
                f.Y += 4;
                f.Text(line.Label, fonts.SmallBold, line.Kind == "initial" ? Orange : line.Kind == "special" ? Red : Gray);
                f.NewLine();
                for (int i = 0; i < line.Items.Count; i++)
                {
                    if (i > 0) f.Text("→", fonts.Body, Gray);
                    RenderItem(f, line.Items[i], ja, fonts);
                }
                f.NewLine(2);
            }
            if (pattern.Note is { } note) { f.Text(note, fonts.Body, SystemColors.ControlText); f.NewLine(); }
            if (pattern.HasRandom)
            {
                f.Text(ja ? "％は選択肢の重み。「連続不可」などで選べない技があるときは、残りの技の重みで選ばれる。"
                          : "Percentages are branch weights. When a move is unavailable (e.g. no repeat), the rest are rolled by their weights.",
                    fonts.Small, Gray);
                f.NewLine();
            }
        }
        return f.Bottom - top;
    }

    static void RenderItem(Flow f, MovePatternItem item, bool ja, Fonts fonts)
    {
        var g = f.G;
        switch (item.Type)
        {
            case "move":
            {
                // 技チップ: 名前＋インテント（＋「必ず1回行う」）を 1 つの枠に入れる
                var tags = item.Intents.Select(i => (Text: MonsterCombatService.GetIntentLabel(i, ja), Color: IntentColor(i))).ToList();
                if (item.Once) tags.Add((ja ? "必ず1回行う" : "always once", Gray));
                var nameSize = Flow.Measure(g, item.Name ?? "", fonts.Bold);
                var tagSizes = tags.Select(t => Flow.Measure(g, t.Text, fonts.Small)).ToList();
                int w = 2 * ChipPadX + nameSize.Width + tagSizes.Sum(s => s.Width + 2 * ChipPadX + 4);
                int h = nameSize.Height + 2 * ChipPadY + 2;
                var r = f.Place(w, h);
                if (!f.Draw) return;
                using (var path = Rounded(r, 5))
                using (var fill = new SolidBrush(Color.FromArgb(244, 240, 230)))
                using (var pen = new Pen(Color.FromArgb(70, 0, 0, 0)))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }
                using (var b = new SolidBrush(SystemColors.ControlText))
                    g.DrawString(item.Name ?? "", fonts.Bold, b, new PointF(r.X + ChipPadX, r.Y + ChipPadY + 1), StringFormat.GenericTypographic);
                int x = r.X + ChipPadX + nameSize.Width + 4;
                for (int i = 0; i < tags.Count; i++)
                {
                    var tr = new Rectangle(x, r.Y + (h - tagSizes[i].Height - 2) / 2, tagSizes[i].Width + 2 * ChipPadX, tagSizes[i].Height + 2);
                    DrawTag(g, tr, tags[i].Text, fonts.Small, tags[i].Color);
                    x += tr.Width + 4;
                }
                return;
            }
            case "random":
            case "cond":
                RenderBranch(f, item, ja, fonts);
                return;
            default:
            {
                var text = item.Type switch
                {
                    "ref" => ja ? $"↩ {item.Name} へ" : $"↩ back to {item.Name}",
                    "start" => ja ? $"{item.Name} から始まる（以降は上と同じ流れ）" : $"Starts at {item.Name} (then as above)",
                    "loop" => ja ? "↻ 以降これを繰り返す" : "↻ repeats from here on",
                    _ => ja ? "以降の行動なし" : "no further moves",
                };
                int avail = Math.Max(60, f.Right - f.Left - 2 * ChipPadX);
                var size = Flow.Measure(g, text, fonts.Small);
                if (size.Width > avail) size = Flow.Measure(g, text, fonts.Small, avail);
                var r = f.Place(Math.Min(size.Width, avail) + 2 * ChipPadX, size.Height + 2 * ChipPadY + 2);
                if (!f.Draw) return;
                using var pen = new Pen(Color.FromArgb(120, Gray)) { DashStyle = DashStyle.Dash };
                using var path = Rounded(r, 5);
                g.DrawPath(pen, path);
                using var b = new SolidBrush(Gray);
                g.DrawString(text, fonts.Small, b,
                    new RectangleF(r.X + ChipPadX, r.Y + ChipPadY + 1, r.Width - 2 * ChipPadX + 2, r.Height), StringFormat.GenericTypographic);
                return;
            }
        }
    }

    /// <summary>乱数分岐／条件分岐の選択肢を枠で囲んで並べる（選択肢 1 つ = 1 行、長ければ折り返す）。</summary>
    static void RenderBranch(Flow f, MovePatternItem item, bool ja, Fonts fonts)
    {
        bool random = item.Type == "random";
        const int Pad = 7;
        int maxInner = Math.Max(80, f.Right - f.Left - 2 * Pad);

        // 中身を (0,0) 起点で計測して枠の大きさを決め、置き場所を確保してから描く
        Size Body(Graphics g, int x, int y, bool draw)
        {
            var inner = new Flow(g, x, y, x + maxInner, draw);
            int usedRight = x;
            void Track() => usedRight = Math.Max(usedRight, inner.X - Gap);
            inner.Text(random ? (ja ? "ランダム" : "Random") : (ja ? "条件で分岐" : "Depends on"), fonts.SmallBold, Orange);
            Track();
            inner.NewLine();
            foreach (var o in item.Options)
            {
                if (o.Percent is { } pct) { inner.Text(pct, fonts.Bold, Orange); Track(); }
                if (!random && o.Condition is { } cond)
                {
                    inner.Text(cond, fonts.Small, SystemColors.ControlText); Track();
                    inner.Text("→", fonts.Body, Gray); Track();
                }
                inner.Text(o.Name, fonts.Bold, SystemColors.ControlText); Track();
                foreach (var t in o.Tags) { inner.Tag(t, fonts.Small, Gray); Track(); }
                if (random && o.Condition is { } hint) { inner.Text(hint, fonts.Small, SystemColors.ControlText); Track(); }
                inner.NewLine();
            }
            return new Size(usedRight - x, inner.Bottom - y);
        }

        var size = Body(f.G, 0, 0, draw: false);
        var r = f.Place(size.Width + 2 * Pad, size.Height + 2 * Pad);
        if (!f.Draw) return;
        using (var pen = new Pen(Color.FromArgb(190, Orange)))
        using (var path = Rounded(r, 5))
            f.G.DrawPath(pen, path);
        Body(f.G, r.X + Pad, r.Y + Pad, draw: true);
    }
}
