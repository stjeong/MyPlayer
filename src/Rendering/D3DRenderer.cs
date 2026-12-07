using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using D2D = Vortice.Direct2D1;
using DW = Vortice.DirectWrite;
using ID2D1Bitmap1 = Vortice.Direct2D1.ID2D1Bitmap1;
using ID2D1Device = Vortice.Direct2D1.ID2D1Device;
using ID2D1DeviceContext = Vortice.Direct2D1.ID2D1DeviceContext;
using ID2D1Factory1 = Vortice.Direct2D1.ID2D1Factory1;
using ID2D1SolidColorBrush = Vortice.Direct2D1.ID2D1SolidColorBrush;
using IDWriteFactory = Vortice.DirectWrite.IDWriteFactory;
using IDWriteTextFormat = Vortice.DirectWrite.IDWriteTextFormat;
using IDWriteTextLayout = Vortice.DirectWrite.IDWriteTextLayout;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace MyPlayer.Rendering;

/// <summary>프레임의 YUV → RGB 변환에 필요한 색 정보.</summary>
internal readonly record struct ColorInfo(YuvMatrix Matrix, bool FullRange);

internal enum YuvMatrix { Bt601, Bt709, Bt2020 }

/// <summary>
/// Direct3D 11 + DXGI 플립 모델 스왑체인으로 영상을 출력한다.
/// - D3D11VA 하드웨어 디코딩 프레임: 디코더 텍스처(NV12/P010)를 GPU 안에서 복사해 바로 사용(CPU 왕복 없음)
/// - 소프트웨어 디코딩 프레임: Y/U/V 평면을 텍스처로 업로드
/// YUV → RGB 변환과 화면 크기 조정은 픽셀 셰이더가 한다.
/// 모든 그리기/스왑체인 작업은 _lock 으로 직렬화한다(비디오 스레드와 UI 스레드가 함께 사용).
/// </summary>
internal sealed class D3DRenderer : IDisposable
{
    // 주의: HLSL 소스에는 ASCII만 사용(비 ASCII 문자가 있으면 컴파일러에 전달되는 길이가 어긋나 잘림)
    private const string ShaderSource = """
        Texture2D texY : register(t0);
        Texture2D texU : register(t1);   // NV12/P010: interleaved UV, planar: U
        Texture2D texV : register(t2);   // planar: V
        SamplerState samp : register(s0);

        cbuffer Params : register(b0)
        {
            float4 row0;      // RGB = dot(row.xyz, YUV) + row.w
            float4 row1;
            float4 row2;
            float2 uvScale;   // visible part of the texture
            uint planar;
            float pad;
        };

        struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

        VSOut VS(uint id : SV_VertexID)
        {
            // one full-screen triangle, no vertex buffer
            VSOut o;
            float2 t = float2((id << 1) & 2, id & 2);
            o.pos = float4(t * float2(2, -2) + float2(-1, 1), 0, 1);
            o.uv = t;
            return o;
        }

        float4 PS(VSOut i) : SV_Target
        {
            float2 uv = i.uv * uvScale;
            float y = texY.Sample(samp, uv).r;
            float2 c = planar != 0
                ? float2(texU.Sample(samp, uv).r, texV.Sample(samp, uv).r)
                : texU.Sample(samp, uv).rg;
            float3 yuv = float3(y, c);
            float3 rgb = float3(dot(row0.xyz, yuv) + row0.w,
                                dot(row1.xyz, yuv) + row1.w,
                                dot(row2.xyz, yuv) + row2.w);
            return float4(saturate(rgb), 1);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShaderParams
    {
        public Vector4 Row0, Row1, Row2;
        public Vector2 UvScale;
        public uint Planar;
        public float Pad;
    }

    private readonly object _lock = new();
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer _paramsBuffer;

    private IDXGISwapChain1? _swapChain;
    private ID3D11RenderTargetView? _rtv;
    private int _bufferW, _bufferH;

    // 현재 프레임 텍스처
    private ID3D11Texture2D? _frameTex;          // NV12/P010 (하드웨어 프레임 복사 대상)
    private readonly ID3D11Texture2D?[] _planeTex = new ID3D11Texture2D?[3]; // Y, U, V (소프트웨어 프레임)
    private readonly ID3D11ShaderResourceView?[] _srv = new ID3D11ShaderResourceView?[3];
    private bool _hasFrame;
    private bool _planar;
    private int _frameW, _frameH;
    private Vector2 _uvScale = Vector2.One;
    private ColorInfo _color;
    private double _aspect = 16.0 / 9;

    // 왼쪽 위 정보 오버레이(Direct2D/DirectWrite로 백 버퍼 위에 그림). 필요할 때 처음 만든다.
    private string? _overlayText;
    private float _dpi = 96;
    private ID2D1Factory1? _d2dFactory;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _d2dContext;
    private ID2D1Bitmap1? _d2dTarget;
    private IDWriteFactory? _dwFactory;
    private IDWriteTextFormat? _textFormat;
    private ID2D1SolidColorBrush? _textBrush;
    private ID2D1SolidColorBrush? _backBrush;

    /// <summary>하드웨어 디코딩(D3D11VA)용 비디오 기능이 있는 장치인지.</summary>
    public bool SupportsVideoDecoding { get; }

    /// <summary>상태바 표시용 어댑터 이름.</summary>
    public string AdapterName { get; } = "";

    /// <summary>FFmpeg에 넘길 ID3D11Device 포인터.</summary>
    public IntPtr DevicePointer => _device.NativePointer;

    public D3DRenderer()
    {
        FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
        var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;

        if (D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, levels, out device, out context).Success)
            SupportsVideoDecoding = true;
        else if (!D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out device, out context).Success)
            D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out device, out context).CheckError();

        _device = device!;
        _context = context!;

        // FFmpeg 디코더 스레드와 렌더링이 같은 즉시 컨텍스트를 쓰므로 멀티스레드 보호를 켠다.
        using (var mt = _device.QueryInterfaceOrNull<ID3D11Multithread>())
            mt?.SetMultithreadProtected(true);

        using (var dxgiDevice = _device.QueryInterface<IDXGIDevice>())
        using (IDXGIAdapter adapter = dxgiDevice.GetAdapter())
            AdapterName = adapter.Description.Description.TrimEnd('\0');

        ReadOnlyMemory<byte> vsCode = Compiler.Compile(ShaderSource, "VS", "video.hlsl", "vs_4_0");
        ReadOnlyMemory<byte> psCode = Compiler.Compile(ShaderSource, "PS", "video.hlsl", "ps_4_0");
        _vs = _device.CreateVertexShader(vsCode.Span);
        _ps = _device.CreatePixelShader(psCode.Span);

        _sampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            ComparisonFunc = ComparisonFunction.Never,
            MaxLOD = float.MaxValue,
        });

        _paramsBuffer = _device.CreateBuffer(new BufferDescription(
            (uint)Marshal.SizeOf<ShaderParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
    }

    #region 창 / 스왑체인 (UI 스레드)

    public void AttachWindow(IntPtr hwnd, int width, int height)
    {
        lock (_lock)
        {
            ReleaseSwapChain();
            _bufferW = Math.Max(1, width);
            _bufferH = Math.Max(1, height);

            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
            using var factory = adapter.GetParent<IDXGIFactory2>();
            var desc = new SwapChainDescription1
            {
                Width = (uint)_bufferW,
                Height = (uint)_bufferH,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                SwapEffect = SwapEffect.FlipDiscard,
                Scaling = Scaling.Stretch,
                AlphaMode = AlphaMode.Ignore,
            };
            _swapChain = factory.CreateSwapChainForHwnd(_device, hwnd, desc);
            factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter);
            CreateRenderTarget();
        }
    }

    public void DetachWindow()
    {
        lock (_lock) ReleaseSwapChain();
    }

    /// <summary>창 크기가 바뀌면 UI 스레드에서 호출한다(ResizeBuffers는 UI 스레드에서만).</summary>
    public void Resize(int width, int height)
    {
        lock (_lock)
        {
            if (_swapChain == null || width <= 0 || height <= 0) return;
            if (width == _bufferW && height == _bufferH) return;
            _rtv?.Dispose();
            _rtv = null;
            ReleaseOverlayTarget();
            _context.ClearState(); // 백 버퍼 참조(렌더 타깃 바인딩)를 모두 해제
            _context.Flush();
            _swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None).CheckError();
            _bufferW = width;
            _bufferH = height;
            CreateRenderTarget();
        }
    }

    private void CreateRenderTarget()
    {
        using ID3D11Texture2D back = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device.CreateRenderTargetView(back);
    }

    private void ReleaseSwapChain()
    {
        _rtv?.Dispose();
        _rtv = null;
        ReleaseOverlayTarget();
        _context.ClearState();
        _context.Flush();
        _swapChain?.Dispose();
        _swapChain = null;
    }

    #endregion

    #region 프레임 입력 (비디오 스레드)

    public void SetAspect(double aspect)
    {
        lock (_lock) _aspect = aspect > 0 ? aspect : 16.0 / 9;
    }

    public void ClearFrame()
    {
        lock (_lock)
        {
            _hasFrame = false;
            _overlayText = null;
        }
    }

    /// <summary>화면 왼쪽 위에 함께 그릴 정보 문구. null이면 그리지 않는다. 다음 Render부터 적용된다.</summary>
    public void SetOverlay(string? text)
    {
        lock (_lock) _overlayText = text;
    }

    /// <summary>UI 스레드: 출력 창의 DPI(오버레이 글자 크기 계산용).</summary>
    public void SetDpi(float dpi)
    {
        lock (_lock) _dpi = dpi > 0 ? dpi : 96;
    }

    /// <summary>
    /// D3D11VA 디코더 출력(텍스처 배열의 한 슬라이스)을 GPU 안에서 복사한다.
    /// </summary>
    public bool SetHardwareFrame(IntPtr texturePtr, int slice, int width, int height, ColorInfo color)
    {
        // FFmpeg 소유 포인터이므로 참조를 하나 늘린 뒤 래핑하고 Dispose로 되돌린다.
        Marshal.AddRef(texturePtr);
        using var src = new ID3D11Texture2D(texturePtr);
        Texture2DDescription sd = src.Description;
        if (sd.Format != Format.NV12 && sd.Format != Format.P010) return false;

        int w = (width + 1) & ~1, h = (height + 1) & ~1;
        w = Math.Min(w, (int)sd.Width);
        h = Math.Min(h, (int)sd.Height);

        lock (_lock)
        {
            if (_frameTex == null || _planar || _frameW != w || _frameH != h ||
                _frameTex.Description.Format != sd.Format)
            {
                ReleaseFrameResources();
                _frameTex = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)w,
                    Height = (uint)h,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = sd.Format,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource,
                });
                bool p010 = sd.Format == Format.P010;
                _srv[0] = _device.CreateShaderResourceView(_frameTex,
                    new ShaderResourceViewDescription(_frameTex, ShaderResourceViewDimension.Texture2D, p010 ? Format.R16_UNorm : Format.R8_UNorm));
                _srv[1] = _device.CreateShaderResourceView(_frameTex,
                    new ShaderResourceViewDescription(_frameTex, ShaderResourceViewDimension.Texture2D, p010 ? Format.R16G16_UNorm : Format.R8G8_UNorm));
                _frameW = w;
                _frameH = h;
                _planar = false;
            }

            _context.CopySubresourceRegion(_frameTex, 0, 0, 0, 0, src, (uint)slice, new Box(0, 0, 0, w, h, 1));
            _uvScale = new Vector2(width / (float)w, height / (float)h);
            _color = color;
            _hasFrame = true;
        }
        return true;
    }

    /// <summary>소프트웨어 디코딩된 YUV 4:2:0 평면 프레임을 업로드한다.</summary>
    public unsafe void SetPlanarFrame(byte* y, int yPitch, byte* u, int uPitch, byte* v, int vPitch,
                                      int width, int height, ColorInfo color)
    {
        int cw = (width + 1) / 2, ch = (height + 1) / 2;
        lock (_lock)
        {
            if (!_planar || _planeTex[0] == null || _frameW != width || _frameH != height)
            {
                ReleaseFrameResources();
                for (int i = 0; i < 3; i++)
                {
                    _planeTex[i] = _device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = (uint)(i == 0 ? width : cw),
                        Height = (uint)(i == 0 ? height : ch),
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.R8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.ShaderResource,
                    });
                    _srv[i] = _device.CreateShaderResourceView(_planeTex[i]!);
                }
                _frameW = width;
                _frameH = height;
                _planar = true;
            }

            _context.UpdateSubresource(_planeTex[0]!, 0, null, (IntPtr)y, (uint)yPitch, 0);
            _context.UpdateSubresource(_planeTex[1]!, 0, null, (IntPtr)u, (uint)uPitch, 0);
            _context.UpdateSubresource(_planeTex[2]!, 0, null, (IntPtr)v, (uint)vPitch, 0);
            _uvScale = Vector2.One;
            _color = color;
            _hasFrame = true;
        }
    }

    private void ReleaseFrameResources()
    {
        for (int i = 0; i < 3; i++)
        {
            _srv[i]?.Dispose(); _srv[i] = null;
            _planeTex[i]?.Dispose(); _planeTex[i] = null;
        }
        _frameTex?.Dispose();
        _frameTex = null;
        _hasFrame = false;
    }

    #endregion

    #region 그리기

    /// <summary>현재 프레임을 화면에 맞춰(가로세로 비율 유지) 그리고 표시한다.</summary>
    public void Render()
    {
        lock (_lock)
        {
            if (_swapChain == null || _rtv == null) return;

            _context.OMSetRenderTargets(_rtv);
            _context.ClearRenderTargetView(_rtv, new Color4(0, 0, 0, 1));

            if (_hasFrame)
            {
                // 레터박스 영역 계산
                float bw = _bufferW, bh = _bufferH;
                float w = bw, h = (float)(bw / _aspect);
                if (h > bh) { h = bh; w = (float)(bh * _aspect); }
                _context.RSSetViewport(new Viewport(MathF.Round((bw - w) / 2), MathF.Round((bh - h) / 2), MathF.Round(w), MathF.Round(h)));

                ShaderParams p = BuildParams(_color, _planar, _uvScale);
                _context.UpdateSubresource(in p, _paramsBuffer);

                _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                _context.IASetInputLayout(null);
                _context.VSSetShader(_vs);
                _context.PSSetShader(_ps);
                _context.PSSetConstantBuffer(0, _paramsBuffer);
                _context.PSSetSampler(0, _sampler);
                _context.PSSetShaderResources(0, _srv!);
                _context.Draw(3, 0);
                _context.PSSetShaderResources(0, new ID3D11ShaderResourceView[3]); // 다음 업로드/복사를 위해 바인딩 해제

                if (_overlayText != null) DrawOverlay(_overlayText);
            }

            // 수직 동기화 1회. 플립 모델이라 창 모드에서도 찢어짐 없이 표시된다.
            _swapChain.Present(1, PresentFlags.None);
        }
    }

    /// <summary>백 버퍼 왼쪽 위에 반투명 배경과 함께 문구를 그린다. 실패해도 영상 출력에는 영향을 주지 않는다.</summary>
    private void DrawOverlay(string text)
    {
        try
        {
            if (_d2dContext == null)
            {
                _d2dFactory = D2D.D2D1.D2D1CreateFactory<ID2D1Factory1>(D2D.FactoryType.MultiThreaded);
                using (var dxgiDevice = _device.QueryInterface<IDXGIDevice>())
                    _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
                _d2dContext = _d2dDevice.CreateDeviceContext(D2D.DeviceContextOptions.None);
                _dwFactory = DW.DWrite.DWriteCreateFactory<IDWriteFactory>();
                _textFormat = _dwFactory.CreateTextFormat("Malgun Gothic", null, DW.FontWeight.Normal,
                    DW.FontStyle.Normal, DW.FontStretch.Normal, 15f, "ko-kr");
                _textBrush = _d2dContext.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 1f));
                _backBrush = _d2dContext.CreateSolidColorBrush(new Color4(0f, 0f, 0f, 0.6f));
            }
            if (_d2dTarget == null)
            {
                using IDXGISurface surface = _swapChain!.GetBuffer<IDXGISurface>(0);
                var props = new D2D.BitmapProperties1(
                    new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
                    96, 96, D2D.BitmapOptions.Target | D2D.BitmapOptions.CannotDraw);
                _d2dTarget = _d2dContext.CreateBitmapFromDxgiSurface(surface, props);
            }

            // DPI를 설정하면 좌표와 글자 크기를 DIP로 다룰 수 있다(PerMonitorV2).
            _d2dContext.Target = _d2dTarget;
            _d2dContext.Dpi = new Vortice.Mathematics.Size(_dpi, _dpi);
            using IDWriteTextLayout layout = _dwFactory!.CreateTextLayout(text, _textFormat!, 2000f, 2000f);
            DW.TextMetrics m = layout.Metrics;
            const float margin = 12f, padX = 10f, padY = 7f;

            _d2dContext.BeginDraw();
            _d2dContext.FillRoundedRectangle(
                new D2D.RoundedRectangle(new System.Drawing.RectangleF(margin, margin, m.Width + padX * 2, m.Height + padY * 2), 6f, 6f),
                _backBrush!);
            _d2dContext.DrawTextLayout(new Vector2(margin + padX, margin + padY), layout, _textBrush!);
            _d2dContext.EndDraw();
            _d2dContext.Target = null;
        }
        catch
        {
            ReleaseOverlayResources(); // 장치 문제 등: 다음 Render에서 다시 만든다.
        }
    }

    private void ReleaseOverlayTarget()
    {
        if (_d2dContext != null) _d2dContext.Target = null;
        _d2dTarget?.Dispose();
        _d2dTarget = null;
    }

    private void ReleaseOverlayResources()
    {
        ReleaseOverlayTarget();
        _textBrush?.Dispose(); _textBrush = null;
        _backBrush?.Dispose(); _backBrush = null;
        _textFormat?.Dispose(); _textFormat = null;
        _dwFactory?.Dispose(); _dwFactory = null;
        _d2dContext?.Dispose(); _d2dContext = null;
        _d2dDevice?.Dispose(); _d2dDevice = null;
        _d2dFactory?.Dispose(); _d2dFactory = null;
    }

    private static ShaderParams BuildParams(ColorInfo color, bool planar, Vector2 uvScale)
    {
        (float kr, float kb) = color.Matrix switch
        {
            YuvMatrix.Bt709 => (0.2126f, 0.0722f),
            YuvMatrix.Bt2020 => (0.2627f, 0.0593f),
            _ => (0.299f, 0.114f),
        };
        float kg = 1 - kr - kb;
        float yScale = color.FullRange ? 1f : 255f / 219f;
        float yOff = color.FullRange ? 0f : 16f / 255f;
        float cScale = color.FullRange ? 1f : 255f / 224f;
        const float cOff = 128f / 255f;

        // R = Y' + 2(1-Kr)·V',  B = Y' + 2(1-Kb)·U',  G = Y' - (2(1-Kb)Kb/Kg)·U' - (2(1-Kr)Kr/Kg)·V'
        float rv = cScale * 2 * (1 - kr);
        float bu = cScale * 2 * (1 - kb);
        float gu = -cScale * 2 * (1 - kb) * kb / kg;
        float gv = -cScale * 2 * (1 - kr) * kr / kg;

        static Vector4 Row(float cy, float cu, float cv, float yOff, float cOff) =>
            new(cy, cu, cv, -(cy * yOff + cu * cOff + cv * cOff));

        return new ShaderParams
        {
            Row0 = Row(yScale, 0, rv, yOff, cOff),
            Row1 = Row(yScale, gu, gv, yOff, cOff),
            Row2 = Row(yScale, bu, 0, yOff, cOff),
            UvScale = uvScale,
            Planar = planar ? 1u : 0u,
        };
    }

    #endregion

    public void Dispose()
    {
        lock (_lock)
        {
            ReleaseFrameResources();
            ReleaseSwapChain();
            ReleaseOverlayResources();
            _paramsBuffer.Dispose();
            _sampler.Dispose();
            _ps.Dispose();
            _vs.Dispose();
            _context.Dispose();
            _device.Dispose();
        }
    }
}
