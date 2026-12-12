using Flyleaf.FFmpeg;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static Flyleaf.FFmpeg.Raw;
using D3D11Texture = Vortice.Direct3D11.ID3D11Texture2D;

namespace Sequence.App.Engine;

internal sealed unsafe class SourceDecoder : IDisposable
{
    private const int TryAgain = -11;

    private readonly AVCodecContext.GetFormat FormatCallback;
    private AVFormatContext* Format;
    private AVCodecContext* Codec;
    private AVPacket* Packet;
    private AVFrame* Frame;
    private SwsContext* Scaler;
    private D3D11Texture? Upload;
    private int StreamIndex;
    private AVRational TimeBase;
    private long StartTime;
    private bool Draining;
    private bool AtStart;

    private readonly bool Separate;

    private SourceDecoder(string FilePath, bool AllowHardware, bool Separate)
    {
        this.Separate = Separate && Gpu.SeparateHardwareDevice != null;
        this.FilePath = FilePath;
        FormatCallback = PickFormat;
        AVFormatContext* Opened = null;
        AVDictionary* Options = null;
        if (avformat_open_input(ref Opened, FilePath, null, ref Options) < 0)
        {
            throw new IOException($"Couldn't open {Path.GetFileName(FilePath)}.");
        }

        Format = Opened;
        avformat_find_stream_info(Format, null);
        AVCodec* Decoder = null;
        StreamIndex = av_find_best_stream(Format, AVMediaType.Video, -1, -1, &Decoder, 0);
        if (StreamIndex < 0 || Decoder == null)
        {
            Dispose();
            throw new InvalidDataException($"{Path.GetFileName(FilePath)} has no video.");
        }

        AVStream* Stream = Format->streams[StreamIndex];
        TimeBase = Stream->time_base;
        StartTime = Format->start_time == AV_NOPTS_VALUE ? 0 : av_rescale_q(Format->start_time, new AVRational { Num = 1, Den = AV_TIME_BASE }, TimeBase);
        Rotation = ReadRotation(Stream);
        AVRational Rate = Stream->avg_frame_rate.Num > 0 ? Stream->avg_frame_rate : Stream->r_frame_rate;
        FrameSeconds = Rate.Num > 0 && Rate.Den > 0 ? (double)Rate.Den / Rate.Num : 1 / 30.0;

        Codec = avcodec_alloc_context3(Decoder);
        avcodec_parameters_to_context(Codec, Stream->codecpar);
        Codec->pkt_timebase = TimeBase;
        if (AllowHardware && (this.Separate ? Gpu.SeparateHardwareDevice : Gpu.HardwareDevice) is var Hardware && Hardware != null)
        {
            Codec->hw_device_ctx = av_buffer_ref(Hardware);
            Codec->get_format = FormatCallback;
            Codec->extra_hw_frames = 4;
            Codec->thread_count = 1;
        }
        else
        {
            Codec->thread_count = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        }

        if (avcodec_open2(Codec, Decoder, null) < 0)
        {
            Dispose();
            throw new InvalidDataException($"Couldn't decode {Path.GetFileName(FilePath)}.");
        }

        Packet = av_packet_alloc();
        Frame = av_frame_alloc();
        AtStart = true;
    }

    public string FilePath { get; }
    public int Rotation { get; }
    public double FrameSeconds { get; }
    public bool Hardware { get; private set; }
    public bool Ended { get; private set; }
    public double Position { get; private set; } = double.NegativeInfinity;

    public static SourceDecoder Open(string FilePath, bool AllowHardware, bool Separate = false) => new(FilePath, AllowHardware, Separate);

    public void Seek(double Seconds)
    {
        long Target = StartTime + (long)Math.Floor(Seconds * TimeBase.Den / TimeBase.Num);
        av_seek_frame(Format, StreamIndex, Target, SeekFlags.Backward);
        avcodec_flush_buffers(Codec);
        Draining = false;
        Ended = false;
        AtStart = Seconds <= FrameSeconds;
        Position = double.NegativeInfinity;
    }

    public GpuFrame? Read(double SkipBefore = double.NegativeInfinity)
    {
        while (true)
        {
            int Result = avcodec_receive_frame(Codec, Frame);
            if (Result == 0)
            {
                GpuFrame? Converted = Convert(SkipBefore);
                av_frame_unref(Frame);
                if (Converted is not null)
                {
                    return Converted;
                }

                continue;
            }

            if (Result != TryAgain)
            {
                Ended = true;
                return null;
            }

            if (av_read_frame(Format, Packet) < 0)
            {
                if (Draining)
                {
                    Ended = true;
                    return null;
                }

                Draining = true;
                avcodec_send_packet(Codec, null);
                continue;
            }

            if (Packet->stream_index == StreamIndex)
            {
                avcodec_send_packet(Codec, Packet);
            }

            av_packet_unref(Packet);
        }
    }

    public void Dispose()
    {
        if (Scaler != null)
        {
            sws_freeContext(Scaler);
            Scaler = null;
        }

        Upload?.Dispose();
        Upload = null;
        Copied?.Dispose();
        Copied = null;
        fixed (AVFrame** Pointer = &Frame)
        {
            av_frame_free(Pointer);
        }

        fixed (AVPacket** Pointer = &Packet)
        {
            av_packet_free(Pointer);
        }

        fixed (AVCodecContext** Pointer = &Codec)
        {
            avcodec_free_context(Pointer);
        }

        fixed (AVFormatContext** Pointer = &Format)
        {
            avformat_close_input(Pointer);
        }
    }

    private GpuFrame? Convert(double SkipBefore)
    {
        long Pts = Frame->best_effort_timestamp != AV_NOPTS_VALUE ? Frame->best_effort_timestamp : Frame->pts;
        if (Pts == AV_NOPTS_VALUE)
        {
            return null;
        }

        double Time = (Pts - StartTime) * (double)TimeBase.Num / TimeBase.Den;
        double Duration = Frame->duration > 0 ? Frame->duration * (double)TimeBase.Num / TimeBase.Den : FrameSeconds;
        if (!AtStart && Time + Duration < SkipBefore - GpuFrame.Tolerance)
        {
            Position = Time;
            return null;
        }

        int Width = Frame->width;
        int Height = Frame->height;
        int EvenWidth = (Width + 1) & ~1;
        int EvenHeight = (Height + 1) & ~1;
        D3D11Texture Texture;
        int Bits = 8;
        if ((AVPixelFormat)Frame->format == AVPixelFormat.D3D11)
        {
            Hardware = true;
            D3D11Texture Decoded = new((nint)Frame->data[0]);
            Format Layout = Decoded.Description.Format;
            Bits = Layout == Vortice.DXGI.Format.P010 ? 10 : 8;
            Texture = Separate ? Share(Gpu.DecodeDevice!, Gpu.DecodeContext!, Decoded, Layout, EvenWidth, EvenHeight) : Copy(Decoded, Layout, EvenWidth, EvenHeight);
        }
        else
        {
            bool Deep = Gpu.SupportsP010 && av_pix_fmt_desc_get((AVPixelFormat)Frame->format) is var Description && Description != null && Description->comp[0].depth > 8;
            Texture = UploadSoftware(EvenWidth, EvenHeight, Deep);
            Bits = Deep ? 10 : 8;
        }

        GpuFrame Result = new(Texture, Width, Height, Matrix(Bits, Height))
        {
            Time = Time,
            Duration = Duration,
            Rotation = Rotation,
            IsFirst = AtStart,
            Transfer = Frame->color_trc switch
            {
                AVColorTransferCharacteristic.SMPTE2084 => 1,
                AVColorTransferCharacteristic.ARIBStdB67 => 2,
                _ => 0
            },
            Wide = Frame->color_primaries == AVColorPrimaries.BT2020
        };
        AtStart = false;
        Position = Time;
        return Result;
    }

    private D3D11Texture Copy(D3D11Texture Decoded, Format Layout, int Width, int Height)
    {
        D3D11Texture Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(Layout, (uint)Width, (uint)Height, 1, 1, BindFlags.ShaderResource));
        Gpu.Context.CopySubresourceRegion(Texture, 0, 0, 0, 0, Decoded, (uint)(nint)Frame->data[1], new Vortice.Mathematics.Box(0, 0, 0, Width, Height, 1));
        return Texture;
    }

    private D3D11Texture Share(Vortice.Direct3D11.ID3D11Device Device, Vortice.Direct3D11.ID3D11DeviceContext Context, D3D11Texture Decoded, Format Layout, int Width, int Height)
    {
        using D3D11Texture Local = Device.CreateTexture2D(new Texture2DDescription(Layout, (uint)Width, (uint)Height, 1, 1, BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.Shared));
        Copied ??= Device.CreateQuery(new QueryDescription(QueryType.Event));
        Context.CopySubresourceRegion(Local, 0, 0, 0, 0, Decoded, (uint)(nint)Frame->data[1], new Vortice.Mathematics.Box(0, 0, 0, Width, Height, 1));
        Context.End(Copied);
        Context.Flush();
        while (!Context.IsDataAvailable(Copied))
        {
            Thread.Yield();
        }

        using IDXGIResource Resource = Local.QueryInterface<IDXGIResource>();
        return Gpu.Device.OpenSharedResource<D3D11Texture>(Resource.SharedHandle);
    }

    private ID3D11Query? Copied;

    private D3D11Texture UploadSoftware(int Width, int Height, bool Deep)
    {
        Format Layout = Deep ? Vortice.DXGI.Format.P010 : Vortice.DXGI.Format.NV12;
        Scaler = sws_getCachedContext(Scaler, Frame->width, Frame->height, (AVPixelFormat)Frame->format, Width, Height, Deep ? AVPixelFormat.P010le : AVPixelFormat.NV12, SwsFlags.Bilinear, null, null, null);
        Texture2DDescription Description = new(Layout, (uint)Width, (uint)Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Write);
        if (Upload is null || Upload.Description.Width != Width || Upload.Description.Height != Height || Upload.Description.Format != Layout)
        {
            Upload?.Dispose();
            Upload = Gpu.Device.CreateTexture2D(Description);
        }

        MappedSubresource Mapped = Gpu.Context.Map(Upload, 0, MapMode.Write);
        byte*[] Planes = [(byte*)Mapped.DataPointer, (byte*)Mapped.DataPointer + Mapped.RowPitch * Height, null, null];
        int[] Strides = [(int)Mapped.RowPitch, (int)Mapped.RowPitch, 0, 0];
        fixed (byte** PlanePointer = Planes)
        fixed (int* StridePointer = Strides)
        {
            sws_scale(Scaler, (byte**)&Frame->data, (int*)&Frame->linesize, 0, Frame->height, PlanePointer, StridePointer);
        }

        Gpu.Context.Unmap(Upload, 0);
        D3D11Texture Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(Layout, (uint)Width, (uint)Height, 1, 1, BindFlags.ShaderResource));
        Gpu.Context.CopyResource(Texture, Upload);
        return Texture;
    }

    private ColorMatrix Matrix(int Bits, int Height)
    {
        (double Kr, double Kb) = Frame->colorspace switch
        {
            AVColorSpace.BT709 => (0.2126, 0.0722),
            AVColorSpace.BT2020Ncl or AVColorSpace.BT2020Cl => (0.2627, 0.0593),
            AVColorSpace.BT470BG or AVColorSpace.SMPTE170M => (0.299, 0.114),
            _ => Height >= 720 ? (0.2126, 0.0722) : (0.299, 0.114)
        };
        bool Squeezed = (AVPixelFormat)Frame->format is AVPixelFormat.YUVJ420P or AVPixelFormat.YUVJ422P or AVPixelFormat.YUVJ444P or AVPixelFormat.YUVJ440P or AVPixelFormat.YUVJ411P;
        return ColorMatrix.Yuv(Kr, Kb, Frame->color_range == AVColorRange.JPEG && !Squeezed, Bits);
    }

    private AVPixelFormat PickFormat(AVCodecContext* Context, AVPixelFormat* Formats)
    {
        for (AVPixelFormat* Candidate = Formats; *Candidate != AVPixelFormat.None; Candidate++)
        {
            if (*Candidate == AVPixelFormat.D3D11)
            {
                return AVPixelFormat.D3D11;
            }
        }

        return avcodec_default_get_format(Context, Formats);
    }

    private static int ReadRotation(AVStream* Stream)
    {
        AVPacketSideData* Side = av_packet_side_data_get(Stream->codecpar->coded_side_data, Stream->codecpar->nb_coded_side_data, AVPacketSideDataType.Displaymatrix);
        if (Side == null || Side->size < 36)
        {
            return 0;
        }

        double Angle = -av_display_rotation_get((int*)Side->data);
        int Rounded = (int)Math.Round(Angle / 90) * 90;
        return ((Rounded % 360) + 360) % 360;
    }
}
