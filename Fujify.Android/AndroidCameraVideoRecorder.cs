using System;
using System.Threading;
using System.Threading.Tasks;
using Android.Media;
using Android.OS;
using Android.Util;
using Android.Views;
using Fujify.Services.Camera;
using Java.Nio;

namespace Fujify.Android
{
    /// <summary>
    /// Hardware H.264/H.265 + AAC MediaCodec/MediaMuxer recorder fed directly by the GLES 3D-LUT camera shader surface.
    /// </summary>
    internal sealed class AndroidCameraVideoRecorder : IDisposable
    {
        private const string Tag = "FujifierVideo";
        private readonly object _muxerLock = new();

        private MediaCodec? _videoEncoder;
        private MediaCodec? _audioEncoder;
        private AudioRecord? _audioRecord;
        private MediaMuxer? _muxer;

        private int _videoTrackIndex = -1;
        private int _audioTrackIndex = -1;
        private bool _muxerStarted;
        private bool _hasAudio;
        private volatile bool _isRecording;

        private Thread? _videoDrainThread;
        private Thread? _audioThread;

        public Surface? InputSurface { get; private set; }
        public int VideoWidth { get; private set; }
        public int VideoHeight { get; private set; }
        public string OutputPath { get; }

        public AndroidCameraVideoRecorder(string outputPath)
        {
            OutputPath = outputPath;
        }

        public bool Start(int width, int height, CameraVideoCodec codec, int frameRate, int bitrateBps, int rotationHint, bool recordAudio)
        {
            try
            {
                // Align dimensions to even numbers for H.264/H.265 compatibility
                VideoWidth = Math.Max(320, (width & ~1));
                VideoHeight = Math.Max(240, (height & ~1));
                _hasAudio = recordAudio;

                string? dir = System.IO.Path.GetDirectoryName(OutputPath);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);

                string mime = codec == CameraVideoCodec.Hevc ? MediaFormat.MimetypeVideoHevc : MediaFormat.MimetypeVideoAvc;
                int fps = Math.Clamp(frameRate, 15, 120);
                int bitrate = Math.Max(1_000_000, bitrateBps);

                var videoFormat = MediaFormat.CreateVideoFormat(mime, VideoWidth, VideoHeight);
                videoFormat.SetInteger(MediaFormat.KeyColorFormat, (int)MediaCodecCapabilities.Formatsurface);
                videoFormat.SetInteger(MediaFormat.KeyBitRate, bitrate);
                videoFormat.SetInteger(MediaFormat.KeyFrameRate, fps);
                videoFormat.SetInteger(MediaFormat.KeyIFrameInterval, 1);

                _videoEncoder = MediaCodec.CreateEncoderByType(mime);
                _videoEncoder.Configure(videoFormat, null, null, MediaCodecConfigFlags.Encode);
                InputSurface = _videoEncoder.CreateInputSurface();
                _videoEncoder.Start();

                _muxer = new MediaMuxer(OutputPath, MuxerOutputType.Mpeg4);
                _muxer.SetOrientationHint(rotationHint);

                if (_hasAudio)
                {
                    if (!TryInitAudio())
                    {
                        _hasAudio = false;
                    }
                }

                _isRecording = true;
                _videoDrainThread = new Thread(DrainVideoLoop) { IsBackground = true, Name = "FujifierVideoDrain" };
                _videoDrainThread.Start();

                if (_hasAudio)
                {
                    _audioThread = new Thread(AudioEncodeLoop) { IsBackground = true, Name = "FujifierAudioEncode" };
                    _audioThread.Start();
                }

                Log.Info(Tag, $"Started LUT video recording: {VideoWidth}x{VideoHeight} {codec} {fps}fps {bitrate / 1000}kbps, rotation={rotationHint}, audio={_hasAudio}, path={OutputPath}");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(Tag, $"Failed to start video recorder: {ex}");
                Cleanup();
                return false;
            }
        }

        private bool TryInitAudio()
        {
            try
            {
                const int sampleRate = 48000;
                int minBuf = AudioRecord.GetMinBufferSize(sampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
                if (minBuf <= 0) return false;

                _audioRecord = new AudioRecord(AudioSource.Mic, sampleRate, ChannelIn.Mono, Encoding.Pcm16bit, Math.Max(minBuf * 2, 4096));
                if (_audioRecord.State != State.Initialized)
                {
                    _audioRecord.Release();
                    _audioRecord = null;
                    return false;
                }

                var audioFormat = MediaFormat.CreateAudioFormat(MediaFormat.MimetypeAudioAac, sampleRate, 1);
                audioFormat.SetInteger(MediaFormat.KeyAacProfile, (int)MediaCodecProfileType.Aacobjectlc);
                audioFormat.SetInteger(MediaFormat.KeyBitRate, 128_000);
                audioFormat.SetInteger(MediaFormat.KeyMaxInputSize, 16384);

                _audioEncoder = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeAudioAac);
                _audioEncoder.Configure(audioFormat, null, null, MediaCodecConfigFlags.Encode);
                _audioEncoder.Start();
                _audioRecord.StartRecording();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn(Tag, $"Audio initialization disabled: {ex.Message}");
                try { _audioRecord?.Release(); } catch { }
                try { _audioEncoder?.Release(); } catch { }
                _audioRecord = null;
                _audioEncoder = null;
                return false;
            }
        }

        public void Stop()
        {
            if (!_isRecording) return;
            _isRecording = false;

            try
            {
                _videoEncoder?.SignalEndOfInputStream();
            }
            catch { }

            try { _videoDrainThread?.Join(2500); } catch { }
            try { _audioThread?.Join(1500); } catch { }

            Cleanup();
        }

        private void DrainVideoLoop()
        {
            var bufInfo = new MediaCodec.BufferInfo();
            while (true)
            {
                var enc = _videoEncoder;
                if (enc == null) break;
                try
                {
                    int idx = enc.DequeueOutputBuffer(bufInfo, 15_000);
                    if (idx == (int)MediaCodecInfoState.TryAgainLater)
                    {
                        if (!_isRecording) break;
                    }
                    else if (idx == (int)MediaCodecInfoState.OutputFormatChanged)
                    {
                        lock (_muxerLock)
                        {
                            if (_muxer != null && _videoTrackIndex < 0)
                            {
                                _videoTrackIndex = _muxer.AddTrack(enc.OutputFormat);
                                TryStartMuxerLocked();
                            }
                        }
                    }
                    else if (idx >= 0)
                    {
                        var outBuf = enc.GetOutputBuffer(idx);
                        if (outBuf != null && (bufInfo.Flags & MediaCodecBufferFlags.CodecConfig) == 0 && bufInfo.Size > 0)
                        {
                            lock (_muxerLock)
                            {
                                if (_muxerStarted && _muxer != null && _videoTrackIndex >= 0)
                                {
                                    outBuf.Position(bufInfo.Offset);
                                    outBuf.Limit(bufInfo.Offset + bufInfo.Size);
                                    _muxer.WriteSampleData(_videoTrackIndex, outBuf, bufInfo);
                                }
                            }
                        }
                        enc.ReleaseOutputBuffer(idx, false);
                        if ((bufInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0) break;
                    }
                }
                catch (Exception ex)
                {
                    if (_isRecording) Log.Warn(Tag, $"Video drain warning: {ex.Message}");
                    break;
                }
            }
        }

        private void AudioEncodeLoop()
        {
            var pcmBuf = new byte[2048];
            var bufInfo = new MediaCodec.BufferInfo();
            long startNs = Java.Lang.JavaSystem.NanoTime();

            while (_isRecording)
            {
                var ar = _audioRecord;
                var enc = _audioEncoder;
                if (ar == null || enc == null) break;

                try
                {
                    int read = ar.Read(pcmBuf, 0, pcmBuf.Length);
                    if (read > 0)
                    {
                        int inIdx = enc.DequeueInputBuffer(10_000);
                        if (inIdx >= 0)
                        {
                            var inBuf = enc.GetInputBuffer(inIdx);
                            inBuf?.Clear();
                            inBuf?.Put(pcmBuf, 0, read);
                            long ptsUs = (Java.Lang.JavaSystem.NanoTime() - startNs) / 1000L;
                            enc.QueueInputBuffer(inIdx, 0, read, ptsUs, MediaCodecBufferFlags.None);
                        }
                    }

                    while (true)
                    {
                        int outIdx = enc.DequeueOutputBuffer(bufInfo, 0);
                        if (outIdx == (int)MediaCodecInfoState.OutputFormatChanged)
                        {
                            lock (_muxerLock)
                            {
                                if (_muxer != null && _audioTrackIndex < 0)
                                {
                                    _audioTrackIndex = _muxer.AddTrack(enc.OutputFormat);
                                    TryStartMuxerLocked();
                                }
                            }
                        }
                        else if (outIdx >= 0)
                        {
                            var outBuf = enc.GetOutputBuffer(outIdx);
                            if (outBuf != null && (bufInfo.Flags & MediaCodecBufferFlags.CodecConfig) == 0 && bufInfo.Size > 0)
                            {
                                lock (_muxerLock)
                                {
                                    if (_muxerStarted && _muxer != null && _audioTrackIndex >= 0)
                                    {
                                        outBuf.Position(bufInfo.Offset);
                                        outBuf.Limit(bufInfo.Offset + bufInfo.Size);
                                        _muxer.WriteSampleData(_audioTrackIndex, outBuf, bufInfo);
                                    }
                                }
                            }
                            enc.ReleaseOutputBuffer(outIdx, false);
                        }
                        else
                        {
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (_isRecording) Log.Warn(Tag, $"Audio loop warning: {ex.Message}");
                    break;
                }
            }

            try
            {
                if (_audioEncoder != null)
                {
                    int inIdx = _audioEncoder.DequeueInputBuffer(10_000);
                    if (inIdx >= 0)
                    {
                        _audioEncoder.QueueInputBuffer(inIdx, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                    }
                }
            }
            catch { }
        }

        private void TryStartMuxerLocked()
        {
            if (_muxerStarted || _muxer == null) return;
            if (_videoTrackIndex < 0) return;
            if (_hasAudio && _audioTrackIndex < 0) return;
            _muxer.Start();
            _muxerStarted = true;
        }

        private void Cleanup()
        {
            lock (_muxerLock)
            {
                if (_muxerStarted && _muxer != null)
                {
                    try { _muxer.Stop(); } catch { }
                }
                _muxerStarted = false;
                try { _muxer?.Release(); } catch { }
                _muxer = null;
            }

            try { _audioRecord?.Stop(); } catch { }
            try { _audioRecord?.Release(); } catch { }
            _audioRecord = null;

            try { _audioEncoder?.Stop(); } catch { }
            try { _audioEncoder?.Release(); } catch { }
            _audioEncoder = null;

            try { _videoEncoder?.Stop(); } catch { }
            try { _videoEncoder?.Release(); } catch { }
            _videoEncoder = null;

            try { InputSurface?.Release(); } catch { }
            InputSurface = null;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
