using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace MoreRolesPlus.Flight;

// 映像で船に巻き付く太い根 1 本。芯の点の並び (位置 3 + 太さ) を渡すと、縒った 3 本の蔓の網を毎フレーム書き直す (形の計算は C++)。
// 場面を出ると描く物は場面ごと消えるので、使い手は Free で網だけを捨てる
internal sealed unsafe class RootTube
{
    internal const int MaxPoints = 96;
    private const int Sub = 2, Cores = 3; // C++ (mrp_flt_root_tube) と同じ値

    private Mesh _mesh;
    private GameObject _go;
    private byte* _buf;
    private int _points, _cap;
    private bool _on;

    internal void Pose(float[] pts, int n, float scale)
    {
        if (_go is null && !Make(n)) return;
        if (n != _points) return;
        int vn;
        fixed (float* p = pts) vn = FlightNative.RootTube(p, n, scale, _buf, _cap);
        if (vn <= 0) { Hide(); return; }
        _mesh.InternalSetVertexBufferData(0, (IntPtr)_buf, 0, 0, vn, ModelBank.Stride, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        if (!_on) { _on = true; _go.SetActive(true); }
    }

    private bool Make(int n)
    {
        int ring = FlightNative.RootRing(), side = ring / Cores, rings = (n - 1) * Sub + 1;
        _points = n;
        _cap = rings * ring;
        _mesh = new Mesh { name = "MrpFlightCineRoot" };
        _mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _mesh.SetVertexBufferParamsFromArray(_cap, ModelBank.Layout());
        if (_buf == null) _buf = (byte*)NativeMemory.AllocZeroed((nuint)(_cap * ModelBank.Stride));
        _mesh.InternalSetVertexBufferData(0, (IntPtr)_buf, 0, 0, _cap, ModelBank.Stride, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        var tri = new int[(rings - 1) * ring * 6];
        int o = 0;
        for (int i = 0; i < rings - 1; i++)
            for (int c = 0; c < Cores; c++)
                for (int j = 0; j < side; j++)
                {
                    int a = i * ring + c * side + j, b = i * ring + c * side + (j + 1) % side;
                    tri[o++] = a; tri[o++] = b; tri[o++] = a + ring;
                    tri[o++] = b; tri[o++] = b + ring; tri[o++] = a + ring;
                }
        _mesh.triangles = tri;
        // 毎フレーム形が変わるので、描く範囲は場面いっぱいに取る
        _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 20000f);
        _go = Arena.CineRoot(_mesh);
        if (_go is null) { Free(); return false; }
        _on = true;
        return true;
    }

    internal void Hide()
    {
        if (!_on) return;
        _on = false;
        if (_go) _go.SetActive(false);
    }

    internal void Free()
    {
        if (_go is not null && _go) UnityEngine.Object.Destroy(_go);
        if (_mesh is not null && _mesh) UnityEngine.Object.Destroy(_mesh);
        NativeMemory.Free(_buf);
        _buf = null;
        _go = null;
        _mesh = null;
        _on = false;
    }
}
