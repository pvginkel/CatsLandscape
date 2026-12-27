using System.Drawing.Imaging;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CatsLandscape.Scene;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace CatsLandscape.Render;

/// <summary>Draws a scene with Direct3D 11, either into a window or into a bitmap.</summary>
public sealed unsafe class Renderer : IDisposable
{
    // In heavy snowfall a 4K screen needs up to 31,000 and a very wide one 55,000. What doesn't fit is left out, on the nearest hill first.
    private const int MaxDots = 65536;
    private const int MaxCats = 64;
    private const int MaxBalls = 64;
    private const int StatusOccluded = 0x087A0001;
    private static readonly Color4 Background = new(0.094f, 0.094f, 0.098f, 1f);

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameConstants
    {
        public Vector2 Size;
        public Vector2 Padding;
        public Color4 Background;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LaneConstants
    {
        public float Row;
        public float Columns;
        public float ColumnWidth;
        public float Left;
        public float Top;
        public float PixelSize;
        public Vector2 Padding;
    }

    private readonly List<IDisposable> _resources = [];
    private readonly int _width;
    private readonly int _height;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGISwapChain1? _swapChain;
    private readonly ID3D11Texture2D _target;
    private readonly ID3D11RenderTargetView _targetView;
    private readonly ID3D11VertexShader _dotVertexShader;
    private readonly ID3D11PixelShader _dotPixelShader;
    private readonly ID3D11VertexShader _ballVertexShader;
    private readonly ID3D11PixelShader _ballPixelShader;
    private readonly ID3D11VertexShader _laneVertexShader;
    private readonly ID3D11PixelShader _lanePixelShader;
    private readonly ID3D11VertexShader _catVertexShader;
    private readonly ID3D11PixelShader _catPixelShader;
    private readonly ID3D11InputLayout _dotLayout;
    private readonly ID3D11InputLayout _ballLayout;
    private readonly ID3D11InputLayout _catLayout;
    private readonly ID3D11Buffer _dots;
    private readonly ID3D11Buffer _balls;
    private readonly ID3D11Buffer _cats;
    private readonly ID3D11ShaderResourceView _catSheet;
    private readonly ID3D11Buffer _frameConstants;
    private readonly ID3D11Buffer _laneConstants;
    private readonly ID3D11Texture2D _surfaces;
    private readonly ID3D11ShaderResourceView _surfacesView;
    private readonly ID3D11BlendState _blend;
    private readonly ID3D11RasterizerState _rasterizer;

    /// <param name="window">The window to draw into, or zero to draw off screen.</param>
    public Renderer(IntPtr window, int width, int height, SnowScene scene)
    {
        _width = width;
        _height = height;

        try
        {
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.Singlethreaded,
                [FeatureLevel.Level_11_0], out _device!, out _context!).CheckError();
            Keep(_context);
            Keep(_device);

            if (window != IntPtr.Zero)
            {
                _swapChain = Keep(CreateSwapChain(window));
                _target = Keep(_swapChain.GetBuffer<ID3D11Texture2D>(0));
            }
            else
            {
                _target = Keep(_device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1, BindFlags.RenderTarget)));
            }
            _targetView = Keep(_device.CreateRenderTargetView(_target));

            var source = ReadShaderSource();
            var dotCode = Compiler.Compile(source, "DotVS", "Shaders.hlsl", "vs_5_0").ToArray();
            _dotVertexShader = Keep(_device.CreateVertexShader(dotCode));
            _dotPixelShader = Keep(_device.CreatePixelShader(Compiler.Compile(source, "DotPS", "Shaders.hlsl", "ps_5_0").Span));
            _laneVertexShader = Keep(_device.CreateVertexShader(Compiler.Compile(source, "LaneVS", "Shaders.hlsl", "vs_5_0").Span));
            _lanePixelShader = Keep(_device.CreatePixelShader(Compiler.Compile(source, "LanePS", "Shaders.hlsl", "ps_5_0").Span));
            _dotLayout = Keep(_device.CreateInputLayout(
                [new InputElementDescription("INSTANCE", 0, Format.R32G32B32A32_Float, 0, 0, InputClassification.PerInstanceData, 1)], dotCode));

            var ballCode = Compiler.Compile(source, "BallVS", "Shaders.hlsl", "vs_5_0").ToArray();
            _ballVertexShader = Keep(_device.CreateVertexShader(ballCode));
            _ballPixelShader = Keep(_device.CreatePixelShader(Compiler.Compile(source, "BallPS", "Shaders.hlsl", "ps_5_0").Span));
            _ballLayout = Keep(_device.CreateInputLayout(
            [
                new InputElementDescription("PLACE", 0, Format.R32G32B32A32_Float, 0, 0, InputClassification.PerInstanceData, 1),
                new InputElementDescription("ANGLE", 0, Format.R32_Float, 16, 0, InputClassification.PerInstanceData, 1)
            ], ballCode));
            _balls = Keep(DynamicBuffer(MaxBalls * sizeof(DrawnBall), BindFlags.VertexBuffer));

            var catCode = Compiler.Compile(source, "CatVS", "Shaders.hlsl", "vs_5_0").ToArray();
            _catVertexShader = Keep(_device.CreateVertexShader(catCode));
            _catPixelShader = Keep(_device.CreatePixelShader(Compiler.Compile(source, "CatPS", "Shaders.hlsl", "ps_5_0").Span));
            _catLayout = Keep(_device.CreateInputLayout(
            [
                new InputElementDescription("PLACE", 0, Format.R32G32B32A32_Float, 0, 0, InputClassification.PerInstanceData, 1),
                new InputElementDescription("DRAWING", 0, Format.R32G32B32A32_Float, 16, 0, InputClassification.PerInstanceData, 1)
            ], catCode));
            _cats = Keep(DynamicBuffer(MaxCats * sizeof(Sprite), BindFlags.VertexBuffer));
            fixed (byte* pixels = CatArt.Pixels)
            {
                _catSheet = Keep(_device.CreateShaderResourceView(Keep(_device.CreateTexture2D(
                    new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)CatArt.SheetWidth, (uint)CatArt.SheetHeight, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable),
                    new SubresourceData(pixels, (uint)CatArt.SheetWidth * 4)))));
            }

            _dots = Keep(DynamicBuffer(MaxDots * sizeof(Dot), BindFlags.VertexBuffer));
            _frameConstants = Keep(DynamicBuffer(sizeof(FrameConstants), BindFlags.ConstantBuffer));
            _laneConstants = Keep(DynamicBuffer(sizeof(LaneConstants), BindFlags.ConstantBuffer));
            _surfaces = Keep(_device.CreateTexture2D(new Texture2DDescription(Format.R32_Float, (uint)scene.Lanes.Max(p => p.Snow.Columns), SnowScene.LaneCount, 1, 1,
                BindFlags.ShaderResource, ResourceUsage.Dynamic, CpuAccessFlags.Write)));
            _surfacesView = Keep(_device.CreateShaderResourceView(_surfaces));
            _blend = Keep(_device.CreateBlendState(BlendDescription.AlphaBlend));
            _rasterizer = Keep(_device.CreateRasterizerState(RasterizerDescription.CullNone));

            Write(_frameConstants, new FrameConstants { Size = new Vector2(width, height), Background = Background });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Draw(SnowScene scene)
    {
        // Two groups per hill: the snow that lies there, and what is in the air.
        Span<int> firstDot = stackalloc int[2 * SnowScene.LaneCount + 1];
        UploadDots(scene, firstDot);
        Span<int> firstBall = stackalloc int[SnowScene.LaneCount + 1];
        UploadBalls(scene, firstBall);
        UploadSurfaces(scene);
        Span<int> firstCat = stackalloc int[SnowScene.LaneCount + 1];
        UploadCats(scene, firstCat);

        _context.ClearRenderTargetView(_targetView, Background);
        _context.OMSetRenderTargets(_targetView);
        _context.OMSetBlendState(_blend);
        _context.RSSetState(_rasterizer);
        _context.RSSetViewport(0, 0, _width, _height);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
        _context.VSSetConstantBuffer(0, _frameConstants);
        _context.PSSetConstantBuffer(0, _frameConstants);
        _context.VSSetConstantBuffer(1, _laneConstants);
        _context.PSSetConstantBuffer(1, _laneConstants);
        _context.PSSetShaderResource(0, _surfacesView);
        _context.PSSetShaderResource(1, _catSheet);

        // Far to near: each hill hides what is behind it. Balls and cats are on its snow, and other flakes fall in front of them.
        for (var lane = 0; lane < SnowScene.LaneCount; lane++)
        {
            UseLane(scene.Lanes[lane], lane);
            DrawLane();
            DrawDots(firstDot[2 * lane], firstDot[2 * lane + 1]);
            DrawBalls(firstBall[lane], firstBall[lane + 1]);
            DrawCats(firstCat[lane], firstCat[lane + 1]);
            DrawDots(firstDot[2 * lane + 1], firstDot[2 * lane + 2]);
        }
    }

    /// <summary>Shows the frame at the next screen refresh. Returns false while the window can't be seen.</summary>
    public bool Present()
    {
        var result = _swapChain!.Present(1, PresentFlags.None);
        result.CheckError();
        return result.Code != StatusOccluded;
    }

    public void Save(string path)
    {
        using var staging = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)_width, (uint)_height, 1, 1,
            BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        _context.CopyResource(staging, _target);
        var map = _context.Map(staging, 0, MapMode.Read);
        using (var bitmap = new Bitmap(_width, _height, (int)map.RowPitch, PixelFormat.Format32bppRgb, map.DataPointer))
            bitmap.Save(path, ImageFormat.Png);
        _context.Unmap(staging, 0);
    }

    public void Dispose()
    {
        for (var i = _resources.Count - 1; i >= 0; i--)
            _resources[i].Dispose();
        _resources.Clear();
    }

    private void UseLane(Lane lane, int row)
    {
        Write(_laneConstants, new LaneConstants
        {
            Row = row,
            Columns = lane.Snow.Columns,
            ColumnWidth = lane.Spacing,
            Left = lane.Left,
            Top = MathF.Floor(lane.Snow.Cover.Min()) - 1,
            PixelSize = lane.PixelSize
        });
    }

    private void DrawLane()
    {
        _context.IASetInputLayout(null);
        _context.VSSetShader(_laneVertexShader);
        _context.PSSetShader(_lanePixelShader);
        _context.Draw(4, 0);
    }

    private void DrawDots(int from, int to)
    {
        _context.IASetVertexBuffer(0, _dots, (uint)sizeof(Dot));
        _context.IASetInputLayout(_dotLayout);
        _context.VSSetShader(_dotVertexShader);
        _context.PSSetShader(_dotPixelShader);
        _context.DrawInstanced(4, (uint)(to - from), 0, (uint)from);
    }

    private void DrawBalls(int from, int to)
    {
        if (from == to)
            return;
        _context.IASetVertexBuffer(0, _balls, (uint)sizeof(DrawnBall));
        _context.IASetInputLayout(_ballLayout);
        _context.VSSetShader(_ballVertexShader);
        _context.PSSetShader(_ballPixelShader);
        _context.DrawInstanced(4, (uint)(to - from), 0, (uint)from);
    }

    private void DrawCats(int from, int to)
    {
        if (from == to)
            return;
        _context.IASetVertexBuffer(0, _cats, (uint)sizeof(Sprite));
        _context.IASetInputLayout(_catLayout);
        _context.VSSetShader(_catVertexShader);
        _context.PSSetShader(_catPixelShader);
        _context.DrawInstanced(4, (uint)(to - from), 0, (uint)from);
    }

    private void UploadCats(SnowScene scene, Span<int> first)
    {
        var map = _context.Map(_cats, 0, MapMode.WriteDiscard);
        var target = new Span<Sprite>((void*)map.DataPointer, MaxCats);
        var count = 0;
        for (var lane = 0; lane < SnowScene.LaneCount; lane++)
        {
            first[lane] = count;
            count += scene.WriteThings(lane, target[count..], false);
            foreach (var cat in scene.Cats)
            {
                if (cat.LaneIndex == lane && count < MaxCats)
                    target[count++] = cat.ToSprite();
            }
            count += scene.WriteThings(lane, target[count..], true);
        }
        first[^1] = count;
        _context.Unmap(_cats, 0);
    }

    private void UploadDots(SnowScene scene, Span<int> first)
    {
        var map = _context.Map(_dots, 0, MapMode.WriteDiscard);
        var target = new Span<Dot>((void*)map.DataPointer, MaxDots);
        first[0] = 0;
        for (var lane = 0; lane < SnowScene.LaneCount; lane++)
        {
            first[2 * lane + 1] = first[2 * lane] + scene.WriteLyingDots(lane, target[first[2 * lane]..]);
            first[2 * lane + 2] = first[2 * lane + 1] + scene.WriteFlyingDots(lane, target[first[2 * lane + 1]..]);
        }
        _context.Unmap(_dots, 0);
    }

    private void UploadBalls(SnowScene scene, Span<int> first)
    {
        var map = _context.Map(_balls, 0, MapMode.WriteDiscard);
        var target = new Span<DrawnBall>((void*)map.DataPointer, MaxBalls);
        first[0] = 0;
        for (var lane = 0; lane < SnowScene.LaneCount; lane++)
            first[lane + 1] = first[lane] + scene.Lanes[lane].Balls.WriteDrawnBalls(target[first[lane]..]);
        _context.Unmap(_balls, 0);
    }

    private void UploadSurfaces(SnowScene scene)
    {
        var map = _context.Map(_surfaces, 0, MapMode.WriteDiscard);
        for (var lane = 0; lane < SnowScene.LaneCount; lane++)
            scene.Lanes[lane].Snow.Cover.CopyTo(new Span<float>((byte*)map.DataPointer + lane * map.RowPitch, scene.Lanes[lane].Snow.Columns));
        _context.Unmap(_surfaces, 0);
    }

    private IDXGISwapChain1 CreateSwapChain(IntPtr window)
    {
        using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        // Copying ("blt") presentation is what Microsoft recommends for a window behind the desktop icons.
        var swapChain = factory.CreateSwapChainForHwnd(_device, window, new SwapChainDescription1
        {
            Width = (uint)_width,
            Height = (uint)_height,
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 1,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.Discard,
            Scaling = Scaling.Stretch,
            AlphaMode = AlphaMode.Unspecified
        });
        factory.MakeWindowAssociation(window, WindowAssociationFlags.IgnoreAll);
        return swapChain;
    }

    private ID3D11Buffer DynamicBuffer(int size, BindFlags use) =>
        _device.CreateBuffer(new BufferDescription((uint)size, use, ResourceUsage.Dynamic, CpuAccessFlags.Write));

    private void Write<T>(ID3D11Buffer buffer, in T value) where T : unmanaged
    {
        var map = _context.Map(buffer, 0, MapMode.WriteDiscard);
        Unsafe.Write((void*)map.DataPointer, value);
        _context.Unmap(buffer, 0);
    }

    private T Keep<T>(T resource) where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }

    private static string ReadShaderSource()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Shaders.hlsl")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
