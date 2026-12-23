using System.Diagnostics;
using AIUsageMonitor.Services;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Metal;
using Microsoft.Maui.Platform;
using UIKit;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private CALayer? _mistLayer;
    private long _mistStarted;
    private static Task<CGImage?>? _normalMist, _emptyMist;

    // The two shapes are independent of account, colour and quota. Compute each
    // loop once on demand, then let Core Animation play it without UI callbacks.
    internal static async Task ReleaseMistAsync()
    {
        var normal = _normalMist;
        var empty = _emptyMist;
        _normalMist = _emptyMist = null;
        if (normal != null) (await normal)?.Dispose();
        if (empty != null) (await empty)?.Dispose();
    }

    private void RemoveMistLayer()
    {
        if (_mistLayer == null) return;
        // Resume the same part of the loop after resizing or re-entering the card.
        double cycles = Stopwatch.GetElapsedTime(_mistStarted).TotalMilliseconds / CardMotion.MistMs;
        _mist.Phase = (float)((_mist.Phase + cycles * Math.Tau) % Math.Tau);
        _mistLayer.RemoveFromSuperLayer();
        _mistLayer.Dispose();
        _mistLayer = null;
        _mist.GpuActive = false;
    }

    private void DrawMist()
    {
        RemoveMistLayer();
        _mistView.Invalidate();
        if (!_mist.Active || !IsLoaded || UIAccessibility.IsReduceMotionEnabled ||
            _mistView.Handler?.PlatformView is not UIView view || view.Bounds.Width <= 0 || view.Bounds.Height <= 0) return;

        bool empty = _mist.Remaining <= 0;
        var frames = empty
            ? _emptyMist ??= Task.Run(() => MistAtlas.Create(true))
            : _normalMist ??= Task.Run(() => MistAtlas.Create(false));
        if (frames is not { IsCompletedSuccessfully: true, Result: { } image }) return;

        using var mask = new CALayer { Frame = view.Bounds, Contents = image, ContentsRect = MistAtlas.Rect(0) };
        using var animation = CAKeyFrameAnimation.FromKeyPath("contentsRect");
        animation.Values = MistAtlas.Frames;
        animation.CalculationMode = "discrete";
        animation.Duration = CardMotion.MistMs / 1000d;
        animation.TimeOffset = _mist.Phase / Math.Tau * animation.Duration;
        animation.RepeatCount = float.PositiveInfinity;
        mask.AddAnimation(animation, MistAnimation);
        _mistLayer = new CALayer
        {
            Frame = view.Bounds, BackgroundColor = _mist.Tint.ToPlatform().CGColor,
            Opacity = empty ? 1 : .52f + .48f * _mist.Remaining, Mask = mask
        };
        view.Layer.InsertSublayer(_mistLayer, 0);
        _mistStarted = Stopwatch.GetTimestamp();
        _mist.GpuActive = true;
    }

    private static class MistAtlas
    {
        private const int Width = HoverMist.Width, Height = HoverMist.Height;
        private const int Count = (int)CardMotion.MistMs * 30 / 1000;
        private const int Columns = 12, Rows = (Count + Columns - 1) / Columns;
        internal static CGRect Rect(int i) => new((double)(i % Columns) / Columns,
            (double)(i / Columns) / Rows, 1d / Columns, 1d / Rows);
        internal static readonly NSValue[] Frames = Enumerable.Range(0, Count)
            .Select(i => NSValue.FromCGRect(Rect(i))).ToArray();

        internal static CGImage? Create(bool empty)
        {
            try
            {
                var device = MTLDevice.SystemDefault;
                if (device == null) return null;
                using var options = new MTLCompileOptions();
                using var library = device.CreateLibrary(Shader, options, out var error);
                if (library == null) throw new InvalidOperationException(error?.LocalizedDescription);
                using var kernel = library.CreateFunction("mist");
                using var pipeline = device.CreateComputePipelineState(kernel, out error);
                if (pipeline == null) throw new InvalidOperationException(error?.LocalizedDescription);
                using var queue = device.CreateCommandQueue();
                using var command = queue?.CommandBuffer();
                using var noise = device.CreateBuffer(HoverMist.Noise, MTLResourceOptions.StorageModeShared);
                int[] layout = [Width, Height, Count, Columns, empty ? 1 : 0];
                using var config = device.CreateBuffer(layout, MTLResourceOptions.StorageModeShared);
                const int bytes = Width * Columns * Height * Rows;
                using var output = device.CreateBuffer((nuint)bytes, MTLResourceOptions.StorageModeShared);
                using var encoder = command?.ComputeCommandEncoder;
                if (command == null || encoder == null || noise == null || config == null || output == null) return null;
                encoder.SetComputePipelineState(pipeline);
                encoder.SetBuffer(noise, 0, 0);
                encoder.SetBuffer(config, 0, 1);
                encoder.SetBuffer(output, 0, 2);
                encoder.DispatchThreadgroups(new MTLSize((Width + 7) / 8, (Height + 7) / 8, Count), new MTLSize(8, 8, 1));
                encoder.EndEncoding();
                command.Commit();
                command.WaitUntilCompleted();
                if (command.Status != MTLCommandBufferStatus.Completed) return null;
                using var context = new CGBitmapContext(output.Contents, Width * Columns, Height * Rows,
                    8, Width * Columns, null, CGImageAlphaInfo.Only);
                return context.ToImage();
            }
            catch (Exception ex)
            {
                Log.Error("Metal unavailable, using CPU hover", ex);
                return null;
            }
        }

        private const string Shader = """
            #include <metal_stdlib>
            using namespace metal;
            float sampleField(float x, float y, constant float *n) {
                int2 i = int2(floor(float2(x,y)));
                float2 f = smoothstep(0.f, 1.f, fract(float2(x,y)));
                int t = (i.y & 63)*64, b = ((i.y+1)&63)*64;
                int l = i.x&63, r = (i.x+1)&63;
                return mix(mix(n[t+l],n[t+r],f.x),mix(n[b+l],n[b+r],f.x),f.y);
            }
            kernel void mist(uint3 pos [[thread_position_in_grid]], constant float *n [[buffer(0)]],
                             constant int *p [[buffer(1)]], device uchar *pixels [[buffer(2)]]) {
                if (pos.x >= p[0] || pos.y >= p[1]) return;
                float x=float(pos.x)/(p[0]-1), y=float(pos.y)/(p[1]-1), phase=6.28318530718f*pos.z/p[2];
                float dx=cos(phase), dy=sin(phase);
                float edge=smoothstep(0.f,.16f,min(x,1-x))*smoothstep(0.f,.18f,min(y,1-y));
                float ripple=.075f*sin(7*x+phase*2)+.04f*cos(13*x-phase);
                float drift=sampleField(3*x+dx,3*y+dy,n);
                float curl=sampleField(6*x-dy,7*(y+ripple)+drift*2+dx,n);
                float detail=sampleField(14*x+dx,17*y+2*curl-dy,n);
                float density=smoothstep(0.f,1.f,.55f+drift+.55f*curl+.22f*detail);
                float a=(.065f+.27f*density);
                if(p[4]!=0) {
                    float path=y+ripple+.16f*drift+.07f*curl;
                    float d=min(abs(path-.36f),abs(path-.66f));
                    a=.025f+smoothstep(0.f,1.f,1-d/.16f)*(.085f+.17f*density);
                }
                a*=edge*.425f;
                uint col = (pos.z % p[3])*p[0]+pos.x, row = (pos.z / p[3])*p[1]+pos.y;
                pixels[row*p[0]*p[3]+col] = uchar(round(a*255.f));
            }
            """;
    }
}
