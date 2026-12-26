using System;
using System.Globalization;
using System.Collections.Generic;

namespace MoreRolesPlus.Options;

// 設定画面のどのタブに並ぶか
public enum Tab
{
    General,
    Crew,
    Impostor,
    Madmate,
    Neutral,
    Addon,
    Ghost,  // 幽霊役職 (死んだ人に後から付くアドオン)
}

// 設定項目の共通部分。値は「選択肢の何番目か」(Index) で持ち、保存・同期もこの番号で行う。
// 役職クラスや [Settings] クラスの static readonly フィールドに置くと、名前 (Key) は
// 「役職名.フィールド名」で自動的に付き、設定画面に並ぶ。番号を手で振る必要はない。
public abstract class Opt
{
    public readonly Text Label;
    public string Key { get; internal set; }

    internal int Index;
    internal readonly int DefaultIndex;

    // 並ぶ見出し (役職名・設定のまとまり)。変更の通知で項目の前に付ける
    internal Registry.Section Section;

    // タブには並べない (別の場所で操作する項目)。保存・同期・検索・ロビーの一覧には入る
    internal bool OffTab;

    // 初期値から変えても名前の右に点を出さない (出現率は既定が 0 = 出ないなので、カードの縁の色で分かる)
    internal bool NoChangeMark;

    // 親の ON/OFF の項目。親が OFF の間は画面にも一覧にも出さない (値はそのまま持つ)
    internal BoolOpt Parent;
    // ほかの項目の値で出し入れする時の条件 (偽の間は親が OFF の時と同じく隠す)
    internal Func<bool> When;
    internal bool Shown => !Blank && (Parent == null || (Parent.Value && Parent.Shown)) && (When == null || When());

    // 値が空で、一覧に並べても意味の無い間 (空の役職の集まりなど)
    internal virtual bool Blank => false;

    internal abstract int Count { get; }

    protected Opt(Text label, int defaultIndex)
    {
        Label = label;
        DefaultIndex = defaultIndex;
        Index = defaultIndex;
    }

    // 設定画面の値の欄に出す文字
    internal abstract string Display();

    // 左右のボタン。数値は端で止まる (押しすぎて反対の端へ飛ばないように)。ON/OFF と文字の選択肢は回る
    internal void Step(int delta)
    {
        Sync();
        int n = Count;
        Index = Wraps ? ((Index + delta) % n + n) % n : Math.Clamp(Index + delta, 0, n - 1);
        OnStepped();
    }

    protected virtual bool Wraps => false;
    internal bool WrapsAround => Wraps;

    // 値を外 (本編の設定) に持つ項目が Index を読み直す。Index を画面に出す前に呼ぶ
    internal virtual void Sync() { }

    // 設定画面で押されて値が変わった後 (本編の設定へ書き写す項目が使う)
    protected virtual void OnStepped() { }

    // ON/OFF の行 (チェックの行) で出すか
    internal virtual bool IsToggle => false;

    // ホストが直前に変えた項目 (客の側だけ・受け取るたびに付け直す)
    internal bool Fresh;

    // 既定値を持つか (値を外に持つ項目は既定がこちらに無い)
    internal virtual bool HasDefault => true;

    // 既定値から変えてあるか
    internal virtual bool Changed
    {
        get
        {
            if (!HasDefault) return false;
            Sync();
            return Index != DefaultIndex;
        }
    }

    // 番号を書いて、押して変えた時と同じ後始末をする (既定へ戻す・取り消し)。変わったら true
    internal bool Restore(int index)
    {
        Sync();
        if (index < 0 || index >= Count || index == Index) return false;
        Index = index;
        OnStepped();
        return true;
    }

    internal bool ResetToDefault() => HasDefault && Restore(DefaultIndex);

    internal void SetIndex(int index)
    {
        if (index >= 0 && index < Count) Index = index;
    }

    // 数値の項目の、番号 index の値 (数値でない項目は null)。打ち込んだ数を設定できる値へ寄せるのに使う
    internal virtual double? ValueAt(int index) => null;
    internal bool Numeric => ValueAt(0) != null;

    // 打ち込んだ字 (全角・単位付きでもよい) を、範囲の中のいちばん近い設定できる値の番号に。数が読めなければ -1
    internal int IndexForInput(string input)
    {
        if (!Numeric || !NumberInput.TryParse(input, out double v)) return -1;
        int n = Count;
        double lo = ValueAt(0).Value, hi = ValueAt(n - 1).Value;
        if (n <= 1 || hi == lo) return 0;
        double i = (v - lo) / (hi - lo) * (n - 1);
        return Math.Clamp((int)Math.Round(i, MidpointRounding.AwayFromZero), 0, n - 1);
    }

    // 打ち込む欄に最初に出す字 (今の値の数だけ)
    internal string InputText()
    {
        Sync();
        var v = ValueAt(Index);
        return v == null ? "" : v.Value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    // 保存は番号でなく値で書く (範囲や刻みを後で変えても、近い値に戻るように)
    internal virtual string Save() => Index.ToString(CultureInfo.InvariantCulture);
    internal virtual void Load(string s)
    {
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) SetIndex(i);
    }
}

public sealed class BoolOpt : Opt
{
    public BoolOpt(string key, bool defaultValue) : base(new Text(key), defaultValue ? 1 : 0) { }
    public BoolOpt(Text label, bool defaultValue) : base(label, defaultValue ? 1 : 0) { }

    public bool Value => Index != 0;
    internal override int Count => 2;
    protected override bool Wraps => true;
    internal override bool IsToggle => true;
    internal override string Display() => Value ? "ON" : "OFF";

    public static implicit operator bool(BoolOpt o) => o.Value;
}

public sealed class IntOpt : Opt
{
    public readonly int Min, Max, StepSize;
    public readonly string Suffix;

    public IntOpt(string key, int defaultValue, int min, int max, int step = 1, string suffix = "")
        : base(new Text(key), Math.Clamp((defaultValue - min) / Math.Max(step, 1), 0, (max - min) / Math.Max(step, 1)))
    {
        Min = min;
        Max = max;
        StepSize = Math.Max(step, 1);
        Suffix = suffix;
    }

    public int Value => Min + Index * StepSize;
    internal override int Count => (Max - Min) / StepSize + 1;
    internal override double? ValueAt(int index) => Min + index * StepSize;
    // 一番上の値の時に数の代わりに出す字 (null = 数のまま)。「最多人数」の上限なし など
    public Text? MaxLabel;

    internal override string Display() =>
        MaxLabel.HasValue && Value >= Max ? MaxLabel.Value.ToString() : Value.ToString(CultureInfo.InvariantCulture) + Suffix;

    internal override string Save() => Value.ToString(CultureInfo.InvariantCulture);
    internal override void Load(string s)
    {
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            Index = Math.Clamp((int)Math.Round((v - Min) / (double)StepSize), 0, Count - 1);
    }

    // 値で書く (範囲の外は端へ寄せる)。変わったら true
    internal bool SetValue(int v)
    {
        int i = Math.Clamp((v - Min) / StepSize, 0, Count - 1);
        if (i == Index) return false;
        Index = i;
        return true;
    }

    public static implicit operator int(IntOpt o) => o.Value;
}

public sealed class FloatOpt : Opt
{
    public readonly float Min, Max, StepSize;
    public readonly string Suffix;

    public FloatOpt(string key, float defaultValue, float min, float max, float step, string suffix = "")
        : base(new Text(key), Math.Clamp((int)Math.Round((defaultValue - min) / step), 0, (int)Math.Round((max - min) / step)))
    {
        Min = min;
        Max = max;
        StepSize = step;
        Suffix = suffix;
    }

    // 値の書き方を替える (本編の行と並べる項目は本編の書き方に揃える。null を返すと既定の書き方)
    public Func<float, string> Format { get; init; }

    public float Value => Min + Index * StepSize;
    internal override int Count => (int)Math.Round((Max - Min) / StepSize) + 1;
    internal override double? ValueAt(int index) => Math.Round(Min + index * (double)StepSize, 4);
    internal override string Display() => Format?.Invoke(Value) ?? Value.ToString("0.##", CultureInfo.InvariantCulture) + Suffix;

    internal override string Save() => Value.ToString("R", CultureInfo.InvariantCulture);
    internal override void Load(string s)
    {
        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
            Index = Math.Clamp((int)Math.Round((v - Min) / StepSize), 0, Count - 1);
    }

    public static implicit operator float(FloatOpt o) => o.Value;
}

// 同じ形の項目を表から作る時の並び。[Settings] クラスの static readonly フィールドに置くと、
// 中の項目は「クラス名.フィールド名.名前」の鍵で並ぶ
public sealed class OptList : List<(string Name, Opt Opt)>
{
    public T Add<T>(string name, T opt) where T : Opt
    {
        Add((name, opt));
        return opt;
    }
}

// 文字の選択肢から 1 つ選ぶ。Value は選ばれた選択肢の番号 (0 から)
public sealed class ChoiceOpt : Opt
{
    private readonly Text[] _choices;

    public ChoiceOpt(string key, int defaultIndex, params Text[] choices)
        : base(new Text(key), Math.Clamp(defaultIndex, 0, Math.Max(choices.Length - 1, 0)))
    {
        _choices = choices.Length > 0 ? choices : [Text.Raw("-")];
    }

    public int Value => Index;
    internal override int Count => _choices.Length;
    protected override bool Wraps => true;
    internal override string Display() => _choices[Index];

    public static implicit operator int(ChoiceOpt o) => o.Value;
}

// 打ち込んだ数を読む。全角の数字・小数点・負の印、後ろの単位 (秒・%・x など) を許す
internal static class NumberInput
{
    private static readonly System.Text.RegularExpressions.Regex Num = new(@"-?(?:\d+(?:\.\d*)?|\.\d+)");

    public static bool TryParse(string input, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;
        string s = input.Normalize(System.Text.NormalizationForm.FormKC)
            .Replace('ー', '-').Replace('−', '-').Replace('‐', '-').Replace('―', '-').Replace('－', '-')
            .Replace('。', '.').Replace('、', '.').Replace(',', '.').Replace(" ", "");
        var m = Num.Match(s);
        return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
