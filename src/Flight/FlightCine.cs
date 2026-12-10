using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 台本どおりの映像の進行役。カメラと船の姿勢は軌道の表を C++ が当てる。ここは表の後ろに付いた台本の出来事
// (敵機を船の枠へ出す・消す・爆発させる・弾を出す) を、表の時刻に合わせて実行する。
// 軌道の種類 2 = 置き物 (相手 = 形の番号・行 = 姿勢 7 + 大きさ 3 + 見えるか)。C++ は読み飛ばし、ここが毎フレーム当てる。
// 曲がって伸びる物の芯 = 'MRPC'・本数 → 本ごとに (始まりのコマ・コマ数・点の数・太さ) とコマごとの点。点の間に根の節を並べる。
// 台本の出来事 = 'MRPX'・個数 → 個数 × (時刻・種類・船の枠・数値 7 つ)。
//   種類 1 = 出す (位置 3・向き 4) / 2 = 消す / 3 = 爆発させて消す / 4 = 弾 (出た所 3・速度 3・寿命)。枠 -1 = 見ている人の船
internal static class FlightCine
{
    private struct Act { public float T; public int Kind, Slot; public float A, B, C, D, E, F, G; }
    private const int Stride = 40;
    private static Act[] _acts = Array.Empty<Act>();
    private static int _next;
    // 自分が出した枠 (片付ける時にだけ触る)
    private static uint _mine;
    private static int _shotFrame;
    // 置き物の軌道 (表の中の行の始まり)。前に当てた値を覚えて、変わらない間は Unity の物に触らない
    private struct Prop { public int Model, At; public float Px, Py, Pz, Sx; public bool Vis, Sent; }
    private static Prop[] _props = Array.Empty<Prop>();
    private static byte[] _data;
    // 根の芯 (出ているコマだけを持つ)。節の置き物は TrackProps 番から、1 本に CurveSegs 個まで
    private struct Curve { public int Start, Frames, Points, At; public float Radius; public bool Shown; }
    private static Curve[] _curves = Array.Empty<Curve>();
    private const int TrackProps = 12, CurveSegs = 13, MaxCurves = 4;
    private static int _frames;
    private static float _rate;
    internal static bool On { get; private set; }
    internal static int Count => _acts.Length;

    internal static bool Load(byte[] data)
    {
        Ctl(0, 0f);
        _acts = Array.Empty<Act>();
        _props = Array.Empty<Prop>();
        _curves = Array.Empty<Curve>();
        _data = null;
        if (!Arena.CineLoad(data)) return false;
        _data = data;
        _acts = Parse(data);
        return true;
    }

    // 表の頭と軌道を飛ばして、後ろの台本の出来事を読む (表の中身は C++ が読み込みの時に確かめてある)
    private static Act[] Parse(byte[] d)
    {
        int frames = BitConverter.ToInt32(d, 12), tracks = BitConverter.ToInt32(d, 16), events = BitConverter.ToInt32(d, 20);
        long at = 24;
        _frames = frames;
        _rate = BitConverter.ToSingle(d, 8);
        var props = new System.Collections.Generic.List<Prop>();
        for (int i = 0; i < tracks; i++)
        {
            int kind = BitConverter.ToInt32(d, (int)at), extra = BitConverter.ToInt32(d, (int)at + 8);
            if (kind == 2 && extra == 4 && props.Count < TrackProps) props.Add(new Prop { Model = BitConverter.ToInt32(d, (int)at + 4), At = (int)at + 12 });
            at += 12 + (long)frames * (7 + extra) * 4;
        }
        _props = props.ToArray();
        at += (long)events * 8;
        if (at + 8 > d.Length || BitConverter.ToUInt32(d, (int)at) != 0x5850524Du) return Array.Empty<Act>();
        int n = BitConverter.ToInt32(d, (int)at + 4);
        at += 8;
        if (n < 0 || n > 4096 || at + (long)n * Stride > d.Length) return Array.Empty<Act>();
        var acts = new Act[n];
        float last = float.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            int o = (int)at + i * Stride;
            float F(int k) => BitConverter.ToSingle(d, o + 12 + k * 4);
            acts[i] = new Act { T = BitConverter.ToSingle(d, o), Kind = BitConverter.ToInt32(d, o + 4), Slot = BitConverter.ToInt32(d, o + 8), A = F(0), B = F(1), C = F(2), D = F(3), E = F(4), F = F(5), G = F(6) };
            // 時刻の順に並んでいない台本は使わない (途中から再生する時に、どこまで済んだかを番号 1 つで持つため)
            if (!(acts[i].T >= last)) return Array.Empty<Act>();
            last = acts[i].T;
        }
        at += (long)n * Stride;
        if (at + 8 <= d.Length && BitConverter.ToUInt32(d, (int)at) == 0x4350524Du)
        {
            int cn = BitConverter.ToInt32(d, (int)at + 4);
            at += 8;
            var cs = new System.Collections.Generic.List<Curve>();
            for (int i = 0; i < cn && i < MaxCurves && at + 16 <= d.Length; i++)
            {
                var c = new Curve { Start = BitConverter.ToInt32(d, (int)at), Frames = BitConverter.ToInt32(d, (int)at + 4), Points = BitConverter.ToInt32(d, (int)at + 8), Radius = BitConverter.ToSingle(d, (int)at + 12), At = (int)at + 16 };
                long size = (long)c.Frames * c.Points * 12;
                if (c.Start < 0 || c.Frames < 1 || c.Points < 2 || c.Points > CurveSegs + 1 || at + 16 + size > d.Length) break;
                cs.Add(c);
                at += 16 + size;
            }
            _curves = cs.ToArray();
        }
        return acts;
    }

    // op: 0 = やめる / 1 = t から再生 / 2 = t で止めて見せ続ける / 3 = 止める・続ける / ほか = 今の時刻を聞くだけ
    internal static float Ctl(int op, float t)
    {
        if (op == 0) { Clear(); return Arena.CineCtl(0, 0f); }
        float now = Arena.CineCtl(op, t);
        if ((op == 1 || op == 2) && now >= 0f)
        {
            On = true;
            Arena.CineHideAim = true;
            Seek(t);
        }
        return now;
    }

    // 時刻 t の時点で出ているはずの敵機だけを出し直す (途中から流す・止めて見る)
    private static void Seek(float t)
    {
        Span<int> last = stackalloc int[FlightNative.MaxShips];
        last.Fill(-1);
        int i = 0;
        for (; i < _acts.Length && _acts[i].T <= t; i++)
        {
            ref Act a = ref _acts[i];
            if (a.Kind >= 1 && a.Kind <= 3 && a.Slot > 0 && a.Slot < last.Length) last[a.Slot] = a.Kind == 1 ? i : -1;
        }
        _next = i;
        Pose(t);
        for (int s = 1; s < last.Length; s++)
        {
            if (last[s] >= 0) Spawn(ref _acts[last[s]]);
            else Remove(s, false);
        }
    }

    private static void Spawn(ref Act a)
    {
        if (a.Slot <= 0 || a.Slot >= FlightNative.MaxShips) return;
        Remove(a.Slot, false);
        if (Arena.CineSpawn(a.Slot, ModelBank.Drone, new Vector3(a.A, a.B, a.C), new Quaternion(a.D, a.E, a.F, a.G))) _mine |= 1u << a.Slot;
    }

    private static void Remove(int slot, bool explode)
    {
        if (slot <= 0 || slot >= FlightNative.MaxShips || (_mine & (1u << slot)) == 0) return;
        Arena.CineRemove(slot, explode);
        _mine &= ~(1u << slot);
    }

    internal static void Tick()
    {
        if (!On) return;
        float t = Arena.CineCtl(-1, 0f);
        // 最後まで流れた (C++ が再生を終えた)
        if (t < 0f) { Clear(); return; }
        Pose(t);
        while (_next < _acts.Length && _acts[_next].T <= t)
        {
            ref Act a = ref _acts[_next++];
            if (a.Kind == 1) Spawn(ref a);
            else if (a.Kind == 2 || a.Kind == 3) Remove(a.Slot, a.Kind == 3);
            else if (a.Kind == 4)
            {
                if (a.Slot > 0 && (_mine & (1u << a.Slot)) == 0) continue;
                Arena.CineBolt(a.Slot, new Vector3(a.A, a.B, a.C), new Vector3(a.D, a.E, a.F), a.G);
                // 砲声は 1 フレームに 1 回 (同じフレームに何発出ても重ねない)
                int f = Time.frameCount;
                if (f != _shotFrame) { _shotFrame = f; FlightSound.Fire(false, a.Slot < 0 ? 1f : 0.45f); }
            }
        }
    }

    private static void Clear()
    {
        if (!On) return;
        On = false;
        Arena.CineHideAim = false;
        for (int s = 1; s < FlightNative.MaxShips; s++) Remove(s, false);
        for (int i = 0; i < _props.Length; i++) { Arena.CinePropHide(i); _props[i].Sent = false; }
        for (int c = 0; c < _curves.Length; c++) HideCurve(c);
    }

    private static void HideCurve(int c)
    {
        if (!_curves[c].Shown) return;
        _curves[c].Shown = false;
        for (int i = 0; i < CurveSegs; i++) Arena.CinePropHide(TrackProps + c * CurveSegs + i);
    }

    // 根: 芯の点の間に節を 1 つずつ置く (付け根は太く、先へ細る)。節の形は縦 (y) に長さ 1
    private static void PoseCurves(float f)
    {
        byte[] d = _data;
        for (int c = 0; c < _curves.Length; c++)
        {
            ref Curve cv = ref _curves[c];
            float lf = f - cv.Start;
            if (lf < 0f || lf > cv.Frames - 1) { HideCurve(c); continue; }
            cv.Shown = true;
            int i0 = Math.Min((int)lf, Math.Max(cv.Frames - 2, 0));
            float u = cv.Frames > 1 ? lf - i0 : 0f;
            int a = cv.At + i0 * cv.Points * 12, b = cv.Frames > 1 ? a + cv.Points * 12 : a;
            float P(int k, int ax) { float x = BitConverter.ToSingle(d, a + (k * 3 + ax) * 4); return x + (BitConverter.ToSingle(d, b + (k * 3 + ax) * 4) - x) * u; }
            float x0 = P(0, 0), y0 = P(0, 1), z0 = P(0, 2);
            for (int k = 0; k < cv.Points - 1; k++)
            {
                float x1 = P(k + 1, 0), y1 = P(k + 1, 1), z1 = P(k + 1, 2);
                float dx = x1 - x0, dy = y1 - y0, dz = z1 - z0;
                float len = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                int h = TrackProps + c * CurveSegs + k;
                if (len < 0.01f) Arena.CinePropHide(h);
                else
                {
                    // 縦 (0,1,0) を節の向きへ回す向き
                    float nx = dx / len, ny = dy / len, nz = dz / len;
                    float qx = nz, qz = -nx, qw = 1f + ny;
                    float qn = MathF.Sqrt(qx * qx + qz * qz + qw * qw);
                    var q = qn < 1e-4f ? new Quaternion(1f, 0f, 0f, 0f) : new Quaternion(qx / qn, 0f, qz / qn, qw / qn);
                    float r = cv.Radius * (1.3f - 0.8f * k / (cv.Points - 1));
                    Arena.CinePropSet(h, ModelBank.RootSeg, true, new Vector3(x0, y0, z0), q, new Vector3(r, len, r));
                }
                x0 = x1; y0 = y1; z0 = z1;
            }
        }
    }

    // 置き物を時刻 t の姿勢へ (前後のコマの間を補う)
    private const int PropStride = 11 * 4;
    private static void Pose(float t)
    {
        if (_data == null || _frames < 2) return;
        float f = Math.Clamp(t * _rate, 0f, _frames - 1);
        PoseCurves(f);
        int i0 = Math.Min((int)f, _frames - 2);
        float u = f - i0;
        byte[] d = _data;
        for (int k = 0; k < _props.Length; k++)
        {
            ref Prop pr = ref _props[k];
            int a = pr.At + i0 * PropStride, b = a + PropStride;
            float A(int j) => BitConverter.ToSingle(d, a + j * 4);
            float L(int j) { float x = BitConverter.ToSingle(d, a + j * 4); return x + (BitConverter.ToSingle(d, b + j * 4) - x) * u; }
            bool vis = A(10) > 0.5f;
            float px = L(0), py = L(1), pz = L(2), sx = L(7);
            if (pr.Sent && vis == pr.Vis && (!vis || (px == pr.Px && py == pr.Py && pz == pr.Pz && sx == pr.Sx))) continue;
            pr.Sent = true; pr.Vis = vis; pr.Px = px; pr.Py = py; pr.Pz = pz; pr.Sx = sx;
            if (!vis) { Arena.CinePropHide(k); continue; }
            // 向きは近い側どうしを足して長さを揃える (書き出しが前のコマと同じ側に揃えてある)
            float qx = L(3), qy = L(4), qz = L(5), qw = L(6);
            float n = MathF.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            if (n < 1e-6f) { qx = qy = qz = 0f; qw = 1f; n = 1f; }
            Arena.CinePropSet(k, pr.Model, true, new Vector3(px, py, pz), new Quaternion(qx / n, qy / n, qz / n, qw / n), new Vector3(sx, L(8), L(9)));
        }
    }

    // 3D の場面を出た (船の物は場面ごと消えている)
    internal static void Reset()
    {
        On = false;
        _mine = 0;
        _next = 0;
        Arena.CineHideAim = false;
        Arena.CinePropForget();
        for (int i = 0; i < _props.Length; i++) _props[i].Sent = false;
        for (int c = 0; c < _curves.Length; c++) _curves[c].Shown = false;
    }
}
