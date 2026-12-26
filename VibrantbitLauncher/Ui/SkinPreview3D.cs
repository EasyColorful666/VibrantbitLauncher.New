using SkiaSharp;
using Vibrant.UI;

namespace VibrantbitLauncher;

/// <summary>
/// 3D 皮肤预览：用 SkiaSharp 自绘标准 Minecraft 人物模型（头 / 身 / 双臂 / 双腿 +
/// 帽子 / 外套 / 袖子 / 裤腿叠加层），支持拖拽旋转与缓慢自动转身。
///
/// <para>
/// 不引入任何 3D 引擎：每个面是一个带 UV 的四边形，绕 Y / X 轴旋转后做背面剔除、
/// 按深度排序（画家算法）并用 <see cref="SKVertices"/> + <see cref="SKImageShader"/>
/// 把 64×64 / 64×32 皮肤贴图映射上去，最后按法线方向压一层简单的方向光。
/// </para>
/// </summary>
public sealed class SkinPreview3D : Element
{
    private readonly record struct Quad(
        (float X, float Y, float Z) A,
        (float X, float Y, float Z) B,
        (float X, float Y, float Z) C,
        (float X, float Y, float Z) D,
        int U, int V, int W, int H,
        bool FlipU,
        bool Overlay);

    private SKImage? _skin;
    private List<Quad> _quads = new();
    private bool _slim;
    private bool _legacy;
    private float _yaw = -0.35f;
    private float _pitch = 0.10f;
    private bool _dragging;
    private double _lastX;
    private double _lastY;
    private long _pauseUntil;

    public SkinPreview3D()
    {
        IsInteractive = true;
        Focusable = true;
        Width = 200;
        Height = 260;
    }

    /// <summary>是否自动缓慢转身；拖拽后会暂停 3 秒。</summary>
    public bool AutoRotate { get; set; } = true;

    /// <summary>加载皮肤 PNG 字节并重建模型（slim 对应 Alex 细手臂）。</summary>
    public void SetSkin(byte[]? pngBytes, bool slim = false)
    {
        _skin?.Dispose();
        _skin = null;
        _quads.Clear();

        if (pngBytes is null or { Length: 0 })
        {
            InvalidateRender();
            return;
        }

        try
        {
            _skin = SKImage.FromEncodedData(pngBytes);
            if (_skin.Width < 64 || _skin.Height < 32)
            {
                _skin.Dispose();
                _skin = null;
                InvalidateRender();
                return;
            }

            _slim = slim;
            _legacy = _skin.Height == 32;
            BuildQuads();
        }
        catch
        {
            _skin = null;
        }

        InvalidateRender();
    }

    /// <summary>从文件加载皮肤。</summary>
    public void SetSkinFile(string? path, bool slim = false)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            SetSkin(null, slim);
            return;
        }

        try { SetSkin(File.ReadAllBytes(path), slim); }
        catch { SetSkin(null, slim); }
    }

    protected override Size MeasureCore(Size available)
        => new(double.IsInfinity(available.Width) ? 200 : available.Width, 260);

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        _dragging = true;
        _lastX = e.Position.X;
        _lastY = e.Position.Y;
        Focus();
        RequestFrame();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_dragging)
            return;

        _yaw += (float)((e.Position.X - _lastX) * 0.015);
        _pitch = Math.Clamp(_pitch + (float)((e.Position.Y - _lastY) * 0.008), -0.45f, 0.60f);
        _lastX = e.Position.X;
        _lastY = e.Position.Y;
        InvalidateRender();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        _dragging = false;
        _pauseUntil = Environment.TickCount64 + 3000;
    }

    public override bool Tick(double dt)
    {
        if (!AutoRotate || _dragging || Environment.TickCount64 < _pauseUntil)
            return false;

        _yaw += (float)(dt * 0.32);
        InvalidateRender();
        return true;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        var canvas = ctx.Canvas;

        // 脚底椭圆投影
        var groundY = (float)(h - 26);
        using (var shadow = new SKPaint
        {
            Color = SKColors.Black.WithAlpha(38),
            IsAntialias = true
        })
        {
            canvas.DrawOval((float)(w / 2), groundY, 44, 8, shadow);
        }

        if (_skin is null || _quads.Count == 0)
            return;

        // 模型高 2 个单位（32 皮肤像素），让脚底落在 groundY 上方一点
        var scale = (float)Math.Min(w / 2.2, h / 2.55);
        var centerX = (float)(w / 2);
        var centerY = (float)(h - 40);
        var cosY = MathF.Cos(_yaw);
        var sinY = MathF.Sin(_yaw);
        var cosP = MathF.Cos(_pitch);
        var sinP = MathF.Sin(_pitch);

        // 光源：左前上方
        var light = Normalize(-0.42f, -0.58f, 0.70f);

        var drawList = new List<(float Depth, Quad Quad, SKPoint[] Points, float Shade)>();

        foreach (var quad in _quads)
        {
            var a = Rotate(quad.A, cosY, sinY, cosP, sinP);
            var b = Rotate(quad.B, cosY, sinY, cosP, sinP);
            var c = Rotate(quad.C, cosY, sinY, cosP, sinP);
            var d = Rotate(quad.D, cosY, sinY, cosP, sinP);

            var n = Cross(
                (b.X - a.X, b.Y - a.Y, b.Z - a.Z),
                (d.X - a.X, d.Y - a.Y, d.Z - a.Z));
            var normal = Normalize(n.X, n.Y, n.Z);

            // 背面剔除
            if (normal.Z <= 0.001f)
                continue;

            var shade = Math.Clamp(0.55f + 0.48f * Math.Max(0,
                normal.X * light.X + normal.Y * light.Y + normal.Z * light.Z), 0.52f, 1.05f);

            var depth = (a.Z + b.Z + c.Z + d.Z) / 4f + (quad.Overlay ? 0.02f : 0f);

            // 显式两个三角形（A,B,C）+（A,C,D），避免 TriangleStrip 绕序歧义
            var pa = Project(a, centerX, centerY, scale);
            var pb = Project(b, centerX, centerY, scale);
            var pc = Project(c, centerX, centerY, scale);
            var pd = Project(d, centerX, centerY, scale);
            var points = new[] { pa, pb, pc, pa, pc, pd };

            drawList.Add((depth, quad, points, shade));
        }

        drawList.Sort((x, y) => x.Depth.CompareTo(y.Depth));

        using var shader = SKShader.CreateImage(_skin, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var texturePaint = new SKPaint
        {
            Shader = shader,
            FilterQuality = SKFilterQuality.None,
            IsAntialias = false
        };

        foreach (var item in drawList)
        {
            var q = item.Quad;
            var sx0 = q.U;
            var sx1 = q.U + q.W;
            if (q.FlipU)
                (sx0, sx1) = (sx1, sx0);

            // SKImageShader 的 localMatrix 为单位矩阵时，纹理坐标直接是图像像素坐标
            var uvA = new SKPoint(sx0, q.V);
            var uvB = new SKPoint(sx1, q.V);
            var uvC = new SKPoint(sx1, q.V + q.H);
            var uvD = new SKPoint(sx0, q.V + q.H);
            var texCoords = new[] { uvA, uvB, uvC, uvA, uvC, uvD };

            using var vertices = SKVertices.CreateCopy(
                SKVertexMode.Triangles, item.Points, texCoords, null);

            canvas.DrawVertices(vertices, SKBlendMode.Src, texturePaint);

            if (item.Shade < 0.99f)
            {
                using var dim = new SKPaint
                {
                    Color = SKColors.Black.WithAlpha((byte)Math.Clamp((1f - item.Shade) * 255f, 0, 150))
                };
                canvas.DrawPath(Polygon(item.Points), dim);
            }
        }
    }

    private static SKPath Polygon(SKPoint[] points)
    {
        var path = new SKPath();
        path.MoveTo(points[0]);
        path.LineTo(points[1]);
        path.LineTo(points[2]);
        path.LineTo(points[^1]);
        path.Close();
        return path;
    }

    private static (float X, float Y, float Z) Rotate(
        (float X, float Y, float Z) p, float cosY, float sinY, float cosP, float sinP)
    {
        var x1 = p.X * cosY + p.Z * sinY;
        var z1 = -p.X * sinY + p.Z * cosY;
        var y2 = p.Y * cosP - z1 * sinP;
        var z2 = p.Y * sinP + z1 * cosP;
        return (x1, y2, z2);
    }

    private static SKPoint Project((float X, float Y, float Z) p, float cx, float cy, float scale)
        => new(cx + p.X * scale, cy + p.Y * scale);

    private static (float X, float Y, float Z) Cross(
        (float X, float Y, float Z) a, (float X, float Y, float Z) b)
        => (a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X);

    private static (float X, float Y, float Z) Normalize(float x, float y, float z)
    {
        var len = MathF.Sqrt(x * x + y * y + z * z);
        return len < 1e-6f ? (0, 0, 1) : (x / len, y / len, z / len);
    }

    // ==================== 模型装配 ====================

    private void BuildQuads()
    {
        var quads = new List<Quad>();

        // 模型单位：16 皮肤像素 = 1 单位，脚底 y = 0
        const float unit = 1f / 16f;
        // 64×32 旧皮肤不支持细手臂，避免 UV 错位
        var armPx = _slim && !_legacy ? 3 : 4;
        var armW = armPx * unit;
        var armX = 4f * unit + armW / 2;

        AddBox(quads, 0, -28 * unit, 0, 8 * unit, 8 * unit, 8 * unit,
            (8, 0, 8, 8), (16, 0, 8, 8), (0, 8, 8, 8), (8, 8, 8, 8), (16, 8, 8, 8), (24, 8, 8, 8),
            _legacy ? null : ((32, 0, 8, 8), (40, 0, 8, 8), (24, 8, 8, 8), (40, 8, 8, 8), (32, 8, 8, 8), (48, 8, 8, 8)));

        AddBox(quads, 0, -18 * unit, 0, 8 * unit, 12 * unit, 4 * unit,
            (20, 16, 8, 4), (28, 16, 8, 4), (16, 20, 4, 12), (20, 20, 8, 12), (28, 20, 4, 12), (32, 20, 8, 12),
            _legacy ? null : ((20, 32, 8, 4), (28, 32, 8, 4), (16, 36, 4, 12), (20, 36, 8, 12), (28, 36, 4, 12), (32, 36, 8, 12)));

        // 右臂（人物右侧，位于观察者左边）
        var rightArmW = armPx;
        AddBox(quads, -armX, -18 * unit, 0, armW, 12 * unit, 4 * unit,
            (44, 16, rightArmW, 4), (44 + rightArmW, 16, rightArmW, 4),
            (40, 20, 4, 12), (44, 20, rightArmW, 12), (44 + rightArmW, 20, 4, 12), (48 + rightArmW, 20, rightArmW, 12),
            _legacy ? null : (
                (44, 32, rightArmW, 4), (44 + rightArmW, 32, rightArmW, 4),
                (40, 36, 4, 12), (44, 36, rightArmW, 12), (44 + rightArmW, 36, 4, 12), (48 + rightArmW, 36, rightArmW, 12)));

        // 左臂：新皮肤有独立 UV，旧皮肤镜像右臂
        if (_legacy)
        {
            AddBox(quads, armX, -18 * unit, 0, armW, 12 * unit, 4 * unit,
                (44, 16, rightArmW, 4), (44 + rightArmW, 16, rightArmW, 4),
                (40, 20, 4, 12), (44, 20, rightArmW, 12), (44 + rightArmW, 20, 4, 12), (48 + rightArmW, 20, rightArmW, 12),
                null, mirrorU: true);
        }
        else
        {
            AddBox(quads, armX, -18 * unit, 0, armW, 12 * unit, 4 * unit,
                (36, 48, rightArmW, 4), (36 + rightArmW, 48, rightArmW, 4),
                (32, 52, 4, 12), (36, 52, rightArmW, 12), (36 + rightArmW, 52, 4, 12), (40 + rightArmW, 52, rightArmW, 12),
                ((52, 48, rightArmW, 4), (52 + rightArmW, 48, rightArmW, 4),
                 (48, 52, 4, 12), (52, 52, rightArmW, 12), (52 + rightArmW, 52, 4, 12), (56 + rightArmW, 52, rightArmW, 12)));
        }

        AddBox(quads, -2 * unit, -6 * unit, 0, 4 * unit, 12 * unit, 4 * unit,
            (4, 16, 4, 4), (8, 16, 4, 4), (0, 20, 4, 12), (4, 20, 4, 12), (8, 20, 4, 12), (12, 20, 4, 12),
            _legacy ? null : ((4, 32, 4, 4), (8, 32, 4, 4), (0, 36, 4, 12), (4, 36, 4, 12), (8, 36, 4, 12), (12, 36, 4, 12)));

        if (_legacy)
        {
            AddBox(quads, 2 * unit, -6 * unit, 0, 4 * unit, 12 * unit, 4 * unit,
                (4, 16, 4, 4), (8, 16, 4, 4), (0, 20, 4, 12), (4, 20, 4, 12), (8, 20, 4, 12), (12, 20, 4, 12),
                null, mirrorU: true);
        }
        else
        {
            AddBox(quads, 2 * unit, -6 * unit, 0, 4 * unit, 12 * unit, 4 * unit,
                (20, 48, 4, 4), (24, 48, 4, 4), (16, 52, 4, 12), (20, 52, 4, 12), (24, 52, 4, 12), (28, 52, 4, 12),
                ((4, 48, 4, 4), (8, 48, 4, 4), (0, 52, 4, 12), (4, 52, 4, 12), (8, 52, 4, 12), (12, 52, 4, 12)));
        }

        _quads = quads;
    }

    private static void AddBox(
        List<Quad> quads,
        float cx, float cy, float cz, float w, float h, float d,
        (int X, int Y, int W, int H) top,
        (int X, int Y, int W, int H) bottom,
        (int X, int Y, int W, int H) right,
        (int X, int Y, int W, int H) front,
        (int X, int Y, int W, int H) left,
        (int X, int Y, int W, int H) back,
        ((int X, int Y, int W, int H) Top, (int X, int Y, int W, int H) Bottom,
         (int X, int Y, int W, int H) Right, (int X, int Y, int W, int H) Front,
         (int X, int Y, int W, int H) Left, (int X, int Y, int W, int H) Back)? overlay = null,
        bool mirrorU = false)
    {
        var x0 = cx - w / 2; var x1 = cx + w / 2;
        var y0 = cy - h / 2; var y1 = cy + h / 2;
        var z0 = cz - d / 2; var z1 = cz + d / 2;

        // 叠加层略微外扩，避免和底层在同一深度打架
        var e = 0.018f;
        var ex0 = x0 - e; var ex1 = x1 + e;
        var ey0 = y0 - e; var ey1 = y1 + e;
        var ez0 = z0 - e; var ez1 = z1 + e;

        AddFaces(quads, x0, x1, y0, y1, z0, z1, top, bottom, right, front, left, back, false, mirrorU);
        if (overlay is { } ov)
            AddFaces(quads, ex0, ex1, ey0, ey1, ez0, ez1, ov.Top, ov.Bottom, ov.Right, ov.Front, ov.Left, ov.Back, true, mirrorU);
    }

    private static void AddFaces(
        List<Quad> quads,
        float x0, float x1, float y0, float y1, float z0, float z1,
        (int X, int Y, int W, int H) top,
        (int X, int Y, int W, int H) bottom,
        (int X, int Y, int W, int H) right,
        (int X, int Y, int W, int H) front,
        (int X, int Y, int W, int H) left,
        (int X, int Y, int W, int H) back,
        bool overlay,
        bool mirrorU)
    {
        var uv = ((int X, int Y, int W, int H) r) => (r.X, r.Y, r.W, r.H);
        quads.Add(new Quad((x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1),
            uv(front).X, uv(front).Y, uv(front).W, uv(front).H, mirrorU, overlay));
        quads.Add(new Quad((x1, y0, z0), (x0, y0, z0), (x0, y1, z0), (x1, y1, z0),
            uv(back).X, uv(back).Y, uv(back).W, uv(back).H, mirrorU, overlay));
        quads.Add(new Quad((x1, y0, z1), (x1, y0, z0), (x1, y1, z0), (x1, y1, z1),
            uv(right).X, uv(right).Y, uv(right).W, uv(right).H, mirrorU, overlay));
        quads.Add(new Quad((x0, y0, z0), (x0, y0, z1), (x0, y1, z1), (x0, y1, z0),
            uv(left).X, uv(left).Y, uv(left).W, uv(left).H, mirrorU, overlay));
        quads.Add(new Quad((x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1),
            uv(top).X, uv(top).Y, uv(top).W, uv(top).H, mirrorU, overlay));
        quads.Add(new Quad((x0, y1, z1), (x1, y1, z1), (x1, y1, z0), (x0, y1, z0),
            uv(bottom).X, uv(bottom).Y, uv(bottom).W, uv(bottom).H, mirrorU, overlay));
    }
}
