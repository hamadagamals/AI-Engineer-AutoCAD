using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Deadlock-free WinMM WAV recorder (CALLBACK_EVENT + background reader thread) for EPLAN Copilot voice input.
    /// </summary>
    internal sealed class EplanWaveInRecorder : IDisposable
    {
        private const int SampleRate = 16000;
        private const short BitsPerSample = 16;
        private const short Channels = 1;
        private const int BufferCount = 4;
        private const int BufferSize = 3200;
        private const uint CALLBACK_EVENT = 0x00050000;
        private const uint WAVE_MAPPER = unchecked((uint)-1);
        private const uint WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
        [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);

        private readonly object _lock = new object();
        private readonly object _cleanupLock = new object();
        private IntPtr _hWaveIn = IntPtr.Zero;
        private AutoResetEvent _dataEvent;
        private Thread _readerThread;
        private byte[][] _rawBuffers;
        private GCHandle[] _bufferPins;
        private IntPtr[] _headerPtrs;
        private MemoryStream _pcmStream;
        private volatile bool _recording;
        private volatile bool _stopping;
        private DateTime _startedUtc;

        public bool IsRecording { get { return _recording; } }
        public int ElapsedSeconds { get { return _recording ? Math.Max(0, (int)(DateTime.UtcNow - _startedUtc).TotalSeconds) : 0; } }

        public void Start()
        {
            if (_recording) return;
            if (waveInGetNumDevs() == 0)
                throw new InvalidOperationException("لم يتم العثور على ميكروفون متصل في الجهاز (No microphone found).");

            WAVEFORMATEX fmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = (ushort)Channels,
                nSamplesPerSec = (uint)SampleRate,
                wBitsPerSample = (ushort)BitsPerSample,
                nBlockAlign = (ushort)(Channels * (BitsPerSample / 8)),
                nAvgBytesPerSec = (uint)(SampleRate * Channels * (BitsPerSample / 8)),
                cbSize = 0
            };

            _pcmStream = new MemoryStream();
            _stopping = false;
            _dataEvent = new AutoResetEvent(false);

            int openRes = waveInOpen(out _hWaveIn, WAVE_MAPPER, ref fmt, _dataEvent.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
            if (openRes != 0 || _hWaveIn == IntPtr.Zero)
            {
                CleanupDevice();
                throw new InvalidOperationException("تعذر فتح الميكروفون (waveInOpen=" + openRes + ").");
            }

            _rawBuffers = new byte[BufferCount][];
            _bufferPins = new GCHandle[BufferCount];
            _headerPtrs = new IntPtr[BufferCount];
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            try
            {
                for (int i = 0; i < BufferCount; i++)
                {
                    _rawBuffers[i] = new byte[BufferSize];
                    _bufferPins[i] = GCHandle.Alloc(_rawBuffers[i], GCHandleType.Pinned);
                    WAVEHDR hdr = new WAVEHDR
                    {
                        lpData = _bufferPins[i].AddrOfPinnedObject(),
                        dwBufferLength = (uint)BufferSize,
                        dwUser = (IntPtr)i
                    };
                    IntPtr ptr = Marshal.AllocHGlobal(hdrSize);
                    Marshal.StructureToPtr(hdr, ptr, false);
                    _headerPtrs[i] = ptr;
                    if (waveInPrepareHeader(_hWaveIn, ptr, hdrSize) != 0) throw new InvalidOperationException("waveInPrepareHeader failed.");
                    if (waveInAddBuffer(_hWaveIn, ptr, hdrSize) != 0) throw new InvalidOperationException("waveInAddBuffer failed.");
                }
                if (waveInStart(_hWaveIn) != 0) throw new InvalidOperationException("waveInStart failed.");
                _startedUtc = DateTime.UtcNow;
                _recording = true;
                _readerThread = new Thread(ReaderLoop) { IsBackground = true, Name = "AIEngineer.Eplan.WaveInReader" };
                _readerThread.Start();
            }
            catch
            {
                CleanupDevice();
                throw;
            }
        }

        private void ReaderLoop()
        {
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            while (!_stopping)
            {
                AutoResetEvent ev = _dataEvent;
                if (ev == null) break;
                try { ev.WaitOne(100); } catch { break; }
                DrainCompletedBuffers(hdrSize, !_stopping);
            }
            DrainCompletedBuffers(hdrSize, false);
        }

        private void DrainCompletedBuffers(int hdrSize, bool requeue)
        {
            IntPtr[] ptrs = _headerPtrs;
            IntPtr handle = _hWaveIn;
            if (ptrs == null) return;
            for (int i = 0; i < ptrs.Length; i++)
            {
                IntPtr ptr = ptrs[i];
                if (ptr == IntPtr.Zero) continue;
                try
                {
                    WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(ptr, typeof(WAVEHDR));
                    if ((hdr.dwFlags & WHDR_DONE) == 0) continue;
                    if (hdr.dwBytesRecorded > 0 && hdr.lpData != IntPtr.Zero)
                    {
                        int n = (int)Math.Min(hdr.dwBytesRecorded, (uint)BufferSize);
                        byte[] chunk = new byte[n];
                        Marshal.Copy(hdr.lpData, chunk, 0, n);
                        lock (_lock) { if (_pcmStream != null) _pcmStream.Write(chunk, 0, n); }
                    }
                    hdr.dwBytesRecorded = 0;
                    hdr.dwFlags &= ~WHDR_DONE;
                    Marshal.StructureToPtr(hdr, ptr, false);
                    if (requeue && !_stopping && handle != IntPtr.Zero)
                        waveInAddBuffer(handle, ptr, hdrSize);
                }
                catch { }
            }
        }

        public byte[] StopAndGetWavBytes(out double durationSec, out int peakAmplitude)
        {
            durationSec = 0.0;
            peakAmplitude = 0;
            if (!_recording && _hWaveIn == IntPtr.Zero) return new byte[0];
            _stopping = true;
            _recording = false;
            CleanupDevice();

            byte[] pcm;
            lock (_lock)
            {
                pcm = _pcmStream != null ? _pcmStream.ToArray() : new byte[0];
                if (_pcmStream != null) { _pcmStream.Dispose(); _pcmStream = null; }
            }
            if (pcm.Length < 2) return new byte[0];
            durationSec = pcm.Length / (double)(SampleRate * Channels * (BitsPerSample / 8));
            for (int i = 0; i + 1 < pcm.Length; i += 2)
            {
                short sample = (short)(pcm[i] | (pcm[i + 1] << 8));
                int abs = sample == short.MinValue ? 32768 : Math.Abs((int)sample);
                if (abs > peakAmplitude) peakAmplitude = abs;
            }
            using (MemoryStream wav = new MemoryStream(44 + pcm.Length))
            using (BinaryWriter bw = new BinaryWriter(wav, Encoding.ASCII))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + pcm.Length);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write(Channels);
                bw.Write(SampleRate);
                bw.Write(SampleRate * Channels * (BitsPerSample / 8));
                bw.Write((short)(Channels * (BitsPerSample / 8)));
                bw.Write(BitsPerSample);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(pcm.Length);
                bw.Write(pcm);
                bw.Flush();
                return wav.ToArray();
            }
        }

        private void CleanupDevice()
        {
            lock (_cleanupLock)
            {
                _stopping = true;
                IntPtr handle = _hWaveIn;
                if (handle != IntPtr.Zero) { try { waveInReset(handle); } catch { } }
                AutoResetEvent ev = _dataEvent;
                if (ev != null) { try { ev.Set(); } catch { } }
                Thread reader = _readerThread;
                _readerThread = null;
                bool readerStopped = true;
                if (reader != null && reader.IsAlive && reader != Thread.CurrentThread)
                {
                    try { readerStopped = reader.Join(1500); } catch { readerStopped = false; }
                }
                _hWaveIn = IntPtr.Zero;

                if (handle != IntPtr.Zero)
                {
                    int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
                    if (_headerPtrs != null)
                    {
                        for (int i = 0; i < _headerPtrs.Length; i++)
                        {
                            IntPtr ptr = _headerPtrs[i];
                            if (ptr != IntPtr.Zero)
                            {
                                try { waveInUnprepareHeader(handle, ptr, hdrSize); } catch { }
                                if (readerStopped)
                                {
                                    try { Marshal.FreeHGlobal(ptr); } catch { }
                                    _headerPtrs[i] = IntPtr.Zero;
                                }
                            }
                        }
                    }
                    try { waveInClose(handle); } catch { }
                }

                if (readerStopped)
                {
                    if (_bufferPins != null)
                    {
                        for (int i = 0; i < _bufferPins.Length; i++)
                            if (_bufferPins[i].IsAllocated) { try { _bufferPins[i].Free(); } catch { } }
                    }
                    if (ev != null) { _dataEvent = null; try { ev.Dispose(); } catch { } }
                    _rawBuffers = null; _bufferPins = null; _headerPtrs = null;
                }
            }
        }

        public void Dispose()
        {
            _stopping = true;
            _recording = false;
            CleanupDevice();
            lock (_lock) { if (_pcmStream != null) { try { _pcmStream.Dispose(); } catch { } _pcmStream = null; } }
        }
    }

    internal static class EplanVoiceTranscriber
    {
        private static readonly HttpClient Http = CreateHttp();

        private static HttpClient CreateHttp()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; } catch { }
            return new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        }

        public static string TranscribeWav(EplanDirectAiConfig cfg, byte[] wavBytes, bool preferArabic)
        {
            if (wavBytes == null || wavBytes.Length <= 44)
                throw new InvalidOperationException(preferArabic ? "لم يتم تسجيل أي بيانات صوتية." : "No audio recorded.");
            if (cfg == null) cfg = EplanDirectAiConfig.Load();

            string gKey = cfg.GetApiKey(EplanDirectAiConfig.ProviderGemini);
            string oKey = cfg.GetApiKey(EplanDirectAiConfig.ProviderOpenAI);
            var errors = new List<string>();

            if (!string.IsNullOrWhiteSpace(gKey))
            {
                try { return TranscribeWithGemini(gKey, cfg.GetModel(EplanDirectAiConfig.ProviderGemini), wavBytes); }
                catch (Exception ex) { errors.Add("Gemini: " + ex.Message); }
            }
            if (!string.IsNullOrWhiteSpace(oKey))
            {
                try { return TranscribeWithOpenAI(oKey, cfg.OpenAIBaseUrl, wavBytes); }
                catch (Exception ex) { errors.Add("OpenAI: " + ex.Message); }
            }
            if (string.IsNullOrWhiteSpace(gKey) && string.IsNullOrWhiteSpace(oKey))
                throw new InvalidOperationException(preferArabic
                    ? "أضف مفتاح Gemini أو OpenAI من [API Keys] لتفعيل الصوت."
                    : "Configure Gemini or OpenAI API key in [API Keys] for voice.");
            throw new InvalidOperationException(string.Join(" | ", errors.ToArray()));
        }

        private static string TranscribeWithGemini(string apiKey, string model, byte[] wavBytes)
        {
            var models = new List<string>();
            string[] candidates = { "gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-3-flash-preview", "gemini-3.1-flash-lite", "gemini-flash-latest", "gemini-flash-lite-latest", model };
            for (int c = 0; c < candidates.Length; c++)
            {
                string cm = (candidates[c] ?? "").Trim();
                if (string.IsNullOrEmpty(cm)) continue;
                if (string.Equals(cm, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cm, "gemini-3.5-flash", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cm, "gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cm, "gemini-3.6-flash", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!models.Contains(cm)) models.Add(cm);
            }

            string b64 = Convert.ToBase64String(wavBytes);
            var body = new Dictionary<string, object>
            {
                { "contents", new object[] {
                    new Dictionary<string, object> {
                        { "role", "user" },
                        { "parts", new object[] {
                            new Dictionary<string, object> { { "inlineData", new Dictionary<string, object> { { "mimeType", "audio/wav" }, { "data", b64 } } } },
                            new Dictionary<string, object> { { "text", "Transcribe this EPLAN Electric P8 electrical engineer voice recording verbatim. Keep Arabic words in Arabic script and technical English terms (EPLAN, Contactor, Breaker, MCCB, MCB, PLC, Terminal, Macro, PlotFrame, PanelLayout, BOM, Excel, LC1D18, NSX100F, kW, mm2, -Q1, -K1) in English. Return ONLY the clean transcription." } }
                        } }
                    }
                } },
                { "generationConfig", new Dictionary<string, object> { { "temperature", 0.0 }, { "maxOutputTokens", 1024 } } }
            };

            string payload = SimpleJson.Serialize(body);
            string lastErr = "Gemini STT failed.";
            for (int i = 0; i < models.Count; i++)
            {
                string url = "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(models[i]) + ":generateContent";
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                        req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());
                        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                        using (var resp = Http.SendAsync(req).GetAwaiter().GetResult())
                        {
                            string raw = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            if (!resp.IsSuccessStatusCode) { lastErr = "HTTP " + (int)resp.StatusCode; continue; }
                            var doc = SimpleJson.DeserializeObject(raw);
                            var cands = (doc != null && doc.ContainsKey("candidates")) ? doc["candidates"] as object[] : null;
                            if (cands != null && cands.Length > 0)
                            {
                                var c0 = cands[0] as Dictionary<string, object>;
                                var content = (c0 != null && c0.ContainsKey("content")) ? c0["content"] as Dictionary<string, object> : null;
                                var parts = (content != null && content.ContainsKey("parts")) ? content["parts"] as object[] : null;
                                if (parts != null)
                                {
                                    var sb = new StringBuilder();
                                    for (int p = 0; p < parts.Length; p++)
                                    {
                                        var pd = parts[p] as Dictionary<string, object>;
                                        if (pd == null) continue;
                                        if (pd.ContainsKey("thought") && pd["thought"] is bool && (bool)pd["thought"]) continue;
                                        if (pd.ContainsKey("text") && pd["text"] != null) sb.Append(pd["text"].ToString());
                                    }
                                    return sb.ToString().Trim();
                                }
                            }
                            return "";
                        }
                    }
                }
                catch (Exception ex) { lastErr = ex.Message; }
            }
            throw new InvalidOperationException(lastErr);
        }

        private static string TranscribeWithOpenAI(string apiKey, string baseUrl, byte[] wavBytes)
        {
            string b = string.IsNullOrWhiteSpace(baseUrl) ? "https://api.openai.com/v1" : baseUrl.Trim().TrimEnd('/');
            string url = b + "/audio/transcriptions";
            using (var form = new MultipartFormDataContent())
            using (var audio = new ByteArrayContent(wavBytes))
            {
                audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(audio, "file", "voice.wav");
                form.Add(new StringContent("whisper-1"), "model");
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                    req.Content = form;
                    using (var resp = Http.SendAsync(req).GetAwaiter().GetResult())
                    {
                        string raw = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        if (!resp.IsSuccessStatusCode)
                            throw new InvalidOperationException("OpenAI STT HTTP " + (int)resp.StatusCode + ": " + raw);
                        var doc = SimpleJson.DeserializeObject(raw);
                        return doc != null && doc.ContainsKey("text") && doc["text"] != null
                            ? Convert.ToString(doc["text"]).Trim()
                            : "";
                    }
                }
            }
        }
    }
}
