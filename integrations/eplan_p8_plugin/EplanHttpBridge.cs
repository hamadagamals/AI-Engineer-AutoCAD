using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Localhost-only HTTP bridge (127.0.0.1:8788) connecting the in-EPLAN C# Script UI
    /// to EPLAN DataModel tools and Multi-LLM BYOK providers.
    /// </summary>
    internal sealed class EplanHttpBridge : IDisposable
    {
        private readonly EplanSessionManager _session;
        private readonly DirectEplanAgent _agent = new DirectEplanAgent();
        private readonly EplanWaveInRecorder _voiceRecorder = new EplanWaveInRecorder();
        private readonly object _voiceLock = new object();
        private readonly object _planLock = new object();
        private readonly int _port;
        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private PendingPlan _pendingPlan;

        private sealed class PendingPlan
        {
            public string PlanId = "";
            public string ElkPath = "";
            public List<StagedPlanStep> Steps = new List<StagedPlanStep>();
        }

        public EplanHttpBridge(EplanSessionManager session, int port)
        {
            _session = session;
            _port = port;
        }

        public void RunBlocking()
        {
            _cts = new CancellationTokenSource();
            _listener = new HttpListener();
            _listener.Prefixes.Add("http://127.0.0.1:" + _port + "/");
            _listener.Start();

            Console.WriteLine("AI-Engineer EPLAN Bridge listening on http://127.0.0.1:" + _port + "/");

            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    HttpListenerContext ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(_ => HandleContext(ctx));
                }
                catch (HttpListenerException)
                {
                    if (_cts.IsCancellationRequested) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }

        private void HandleContext(HttpListenerContext ctx)
        {
            int status = 200;
            object payload;

            try
            {
                string path = (ctx.Request.Url != null ? ctx.Request.Url.AbsolutePath : "/").TrimEnd('/').ToLowerInvariant();
                if (string.IsNullOrEmpty(path)) path = "/";
                string method = (ctx.Request.HttpMethod ?? "GET").ToUpperInvariant();

                if (method == "GET" && path == "/health")
                {
                    var cfg = EplanDirectAiConfig.Load();
                    payload = new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "service", "AI-Engineer EPLAN Bridge" },
                        { "license", _session.LicenseName },
                        { "provider", cfg.Provider },
                        { "model", cfg.GetModel(cfg.Provider) }
                    };
                }
                else if (method == "GET" && path == "/api/config")
                {
                    var cfg = EplanDirectAiConfig.Load();
                    payload = new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "provider", cfg.Provider },
                        { "geminiModel", cfg.GeminiModel },
                        { "claudeModel", cfg.ClaudeModel },
                        { "openAIModel", cfg.OpenAIModel },
                        { "openAIBaseUrl", cfg.OpenAIBaseUrl },
                        { "hasGeminiKey", !string.IsNullOrWhiteSpace(cfg.GeminiApiKey) },
                        { "hasClaudeKey", !string.IsNullOrWhiteSpace(cfg.ClaudeApiKey) },
                        { "hasOpenAIKey", !string.IsNullOrWhiteSpace(cfg.OpenAIApiKey) }
                    };
                }
                else if (method == "POST" && path == "/api/config")
                {
                    var body = ReadJsonBody(ctx.Request);
                    var cfg = EplanDirectAiConfig.Load();
                    if (body.ContainsKey("provider")) cfg.Provider = EplanSafety.GetArgString(body, "provider", cfg.Provider);
                    if (body.ContainsKey("geminiApiKey") && !string.IsNullOrWhiteSpace(EplanSafety.GetArgString(body, "geminiApiKey")))
                        cfg.GeminiApiKey = EplanSafety.GetArgString(body, "geminiApiKey");
                    if (body.ContainsKey("geminiModel")) cfg.GeminiModel = EplanSafety.GetArgString(body, "geminiModel", cfg.GeminiModel);
                    if (body.ContainsKey("claudeApiKey") && !string.IsNullOrWhiteSpace(EplanSafety.GetArgString(body, "claudeApiKey")))
                        cfg.ClaudeApiKey = EplanSafety.GetArgString(body, "claudeApiKey");
                    if (body.ContainsKey("claudeModel")) cfg.ClaudeModel = EplanSafety.GetArgString(body, "claudeModel", cfg.ClaudeModel);
                    if (body.ContainsKey("openAIApiKey") && !string.IsNullOrWhiteSpace(EplanSafety.GetArgString(body, "openAIApiKey")))
                        cfg.OpenAIApiKey = EplanSafety.GetArgString(body, "openAIApiKey");
                    if (body.ContainsKey("openAIModel")) cfg.OpenAIModel = EplanSafety.GetArgString(body, "openAIModel", cfg.OpenAIModel);
                    if (body.ContainsKey("openAIBaseUrl")) cfg.OpenAIBaseUrl = EplanSafety.GetArgString(body, "openAIBaseUrl", cfg.OpenAIBaseUrl);
                    cfg.Save();
                    payload = new Dictionary<string, object> { { "ok", true } };
                }
                else if (method == "POST" && path == "/api/eplan/op")
                {
                    var body = ReadJsonBody(ctx.Request);
                    string op = EplanSafety.GetArgString(body, "operation", "");
                    string elk = EplanSafety.GetArgString(body, "elkPath", "");
                    var opArgs = body.ContainsKey("args") && body["args"] is Dictionary<string, object>
                        ? (Dictionary<string, object>)body["args"]
                        : new Dictionary<string, object>();
                    payload = _session.ExecuteOperation(op, elk, opArgs);
                }
                else if (method == "POST" && path == "/api/chat")
                {
                    var body = ReadJsonBody(ctx.Request);
                    string msg = EplanSafety.GetArgString(body, "message", "");
                    string elk = EplanSafety.GetArgString(body, "elkPath", "");
                    string prov = EplanSafety.GetArgString(body, "provider", "");
                    string model = EplanSafety.GetArgString(body, "model", "");
                    bool isArabic = EplanSafety.GetArgBool(body, "isArabic", true);
                    bool confirmBeforeWrite = EplanSafety.GetArgBool(body, "confirmBeforeWrite", false);

                    string normalizedMsg = msg.Trim();
                    bool isApprovePhrase = normalizedMsg == "تمام" ||
                        string.Equals(normalizedMsg, "approve", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(normalizedMsg, "ok", StringComparison.OrdinalIgnoreCase) ||
                        normalizedMsg == "موافق";

                    PendingPlan activePlan;
                    lock (_planLock) { activePlan = _pendingPlan; }

                    if (isApprovePhrase && activePlan != null && activePlan.Steps.Count > 0)
                    {
                        payload = ExecutePendingPlan(activePlan);
                    }
                    else
                    {
                        try
                        {
                            var cfg = EplanDirectAiConfig.Load();
                            EplanAgentReply reply = _agent.SendAsync(
                                cfg, prov, model, elk, msg, isArabic, confirmBeforeWrite,
                                (toolName, toolArgs) => _session.ExecuteOperation(toolName, elk, toolArgs)
                            ).GetAwaiter().GetResult();

                            string planId = "";
                            var stagedDtos = new List<Dictionary<string, object>>();
                            if (reply.StagedSteps != null && reply.StagedSteps.Count > 0)
                            {
                                planId = Guid.NewGuid().ToString("N");
                                lock (_planLock)
                                {
                                    _pendingPlan = new PendingPlan
                                    {
                                        PlanId = planId,
                                        ElkPath = elk,
                                        Steps = new List<StagedPlanStep>(reply.StagedSteps)
                                    };
                                }
                                foreach (var st in reply.StagedSteps)
                                {
                                    stagedDtos.Add(new Dictionary<string, object> { { "tool", st.Tool }, { "args", st.Args } });
                                }
                            }

                            payload = new Dictionary<string, object>
                            {
                                { "ok", true },
                                { "reply", reply.Text },
                                { "executedTools", reply.ExecutedTools },
                                { "mutatedProject", reply.MutatedProject },
                                { "guardTriggered", reply.GuardTriggered },
                                { "newElkPath", reply.CreatedElkPath ?? "" },
                                { "focusPageName", reply.FocusPageName ?? "" },
                                { "awaitingApproval", stagedDtos.Count > 0 },
                                { "pendingPlanId", planId },
                                { "pendingSteps", stagedDtos }
                            };
                        }
                        catch (Exception chatEx)
                        {
                            payload = new Dictionary<string, object>
                            {
                                { "ok", false },
                                { "reply", "تنبيه: " + chatEx.Message },
                                { "error", chatEx.Message }
                            };
                        }
                    }
                }
                else if (method == "POST" && path == "/api/plan/approve")
                {
                    var body = ReadJsonBody(ctx.Request);
                    string reqPlanId = EplanSafety.GetArgString(body, "planId", "");
                    PendingPlan activePlan;
                    lock (_planLock) { activePlan = _pendingPlan; }
                    if (activePlan == null || (!string.IsNullOrEmpty(reqPlanId) && activePlan.PlanId != reqPlanId))
                    {
                        status = 404;
                        payload = new Dictionary<string, object> { { "ok", false }, { "error", "No matching pending plan." } };
                    }
                    else
                    {
                        payload = ExecutePendingPlan(activePlan);
                    }
                }
                else if (method == "POST" && path == "/api/plan/reject")
                {
                    lock (_planLock) { _pendingPlan = null; }
                    payload = new Dictionary<string, object> { { "ok", true }, { "reply", "Pending plan discarded. No changes were applied." } };
                }
                else if (method == "POST" && path == "/api/eplan/rollback")
                {
                    var body = ReadJsonBody(ctx.Request);
                    string elk = EplanSafety.GetArgString(body, "elkPath", "");
                    payload = _session.ExecuteOperation("rollback_last_mutation", elk, new Dictionary<string, object>());
                }
                else if (method == "POST" && path == "/api/voice/start")
                {
                    lock (_voiceLock)
                    {
                        if (_voiceRecorder.IsRecording)
                        {
                            double d; int pk;
                            _voiceRecorder.StopAndGetWavBytes(out d, out pk);
                        }
                        _voiceRecorder.Start();
                    }
                    payload = new Dictionary<string, object> { { "ok", true }, { "recording", true } };
                }
                else if (method == "POST" && path == "/api/voice/stop")
                {
                    byte[] wav;
                    double dur;
                    int peak;
                    lock (_voiceLock)
                    {
                        wav = _voiceRecorder.StopAndGetWavBytes(out dur, out peak);
                    }
                    if (wav == null || wav.Length <= 44 || peak < 80)
                    {
                        payload = new Dictionary<string, object>
                        {
                            { "ok", false },
                            { "durationSec", Math.Round(dur, 2) },
                            { "peakAmplitude", peak },
                            { "error", "لم يتم التقاط صوت واضح من الميكروفون. تأكد من الميكروفون وحاول مرة أخرى." }
                        };
                    }
                    else
                    {
                        var cfg = EplanDirectAiConfig.Load();
                        string transcript = EplanVoiceTranscriber.TranscribeWav(cfg, wav, true);
                        payload = new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "transcript", transcript },
                            { "durationSec", Math.Round(dur, 2) },
                            { "peakAmplitude", peak }
                        };
                    }
                }
                else if (method == "POST" && path == "/api/voice/cancel")
                {
                    lock (_voiceLock)
                    {
                        if (_voiceRecorder.IsRecording)
                        {
                            double d; int pk;
                            _voiceRecorder.StopAndGetWavBytes(out d, out pk);
                        }
                    }
                    payload = new Dictionary<string, object> { { "ok", true } };
                }
                else if (method == "POST" && path == "/api/chat/clear")
                {
                    _agent.ClearHistory();
                    payload = new Dictionary<string, object> { { "ok", true } };
                }
                else
                {
                    status = 404;
                    payload = new Dictionary<string, object> { { "ok", false }, { "error", "Endpoint not found." } };
                }
            }
            catch (Exception ex)
            {
                status = 500;
                payload = new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }

            WriteJsonResponse(ctx.Response, status, payload);
        }

        private Dictionary<string, object> ExecutePendingPlan(PendingPlan plan)
        {
            var stepResults = new List<Dictionary<string, object>>();
            var failures = new List<string>();
            int okCount = 0;
            string activeElk = plan.ElkPath ?? "";
            string newElk = "";
            string focusPage = "";

            foreach (var st in plan.Steps)
            {
                var res = _session.ExecuteOperation(st.Tool, activeElk, st.Args);
                bool stepOk = EplanSafety.GetArgBool(res, "ok", false);
                if (stepOk)
                {
                    okCount++;
                    string maybeNew = EplanSafety.GetArgString(res, "elkPath", "");
                    if (!string.IsNullOrEmpty(maybeNew))
                    {
                        activeElk = maybeNew;
                        newElk = maybeNew;
                    }
                    string fp = EplanSafety.GetArgString(res, "focusPageName", "");
                    if (string.IsNullOrEmpty(fp)) fp = EplanSafety.GetArgString(res, "pageName", "");
                    if (string.IsNullOrEmpty(fp)) fp = EplanSafety.GetArgString(res, "page", "");
                    if (!string.IsNullOrEmpty(fp)) focusPage = fp;
                }
                else
                {
                    failures.Add(st.Tool + ": " + EplanSafety.GetArgString(res, "error", "Failed"));
                }
                stepResults.Add(new Dictionary<string, object> { { "tool", st.Tool }, { "result", res } });
            }

            if (string.IsNullOrEmpty(focusPage) && okCount > 0 && !string.IsNullOrEmpty(activeElk))
            {
                try
                {
                    var pgList = _session.ExecuteOperation("list_pages", activeElk, new Dictionary<string, object> { { "limit", 1 } });
                    var pagesArr = pgList.ContainsKey("pages") ? pgList["pages"] as List<Dictionary<string, object>> : null;
                    if (pagesArr != null && pagesArr.Count > 0)
                        focusPage = EplanSafety.GetArgString(pagesArr[0], "name", "");
                }
                catch { }
            }

            lock (_planLock) { _pendingPlan = null; }
            string summary = failures.Count == 0
                ? "تم اعتماد وتنفيذ الخطة بنجاح (" + okCount + " خطوة) مع حفظ نسخة احتياطية."
                : "تم تنفيذ " + okCount + " من " + stepResults.Count + " خطوة، مع أخطاء: " + string.Join(" | ", failures.ToArray());

            return new Dictionary<string, object>
            {
                { "ok", failures.Count == 0 },
                { "mutatedProject", okCount > 0 },
                { "newElkPath", newElk },
                { "focusPageName", focusPage },
                { "executedPlanSteps", stepResults },
                { "reply", summary }
            };
        }

        private static Dictionary<string, object> ReadJsonBody(HttpListenerRequest req)
        {
            using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
            {
                string raw = reader.ReadToEnd();
                return SimpleJson.DeserializeObject(raw) ?? new Dictionary<string, object>();
            }
        }

        private static void WriteJsonResponse(HttpListenerResponse resp, int statusCode, object payload)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(SimpleJson.Serialize(payload));
                resp.StatusCode = statusCode;
                resp.ContentType = "application/json; charset=utf-8";
                resp.ContentLength64 = bytes.Length;
                resp.OutputStream.Write(bytes, 0, bytes.Length);
                resp.OutputStream.Close();
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            if (_cts != null) _cts.Cancel();
            try { _voiceRecorder.Dispose(); } catch { }
            if (_listener != null)
            {
                try { _listener.Stop(); _listener.Close(); } catch { }
            }
        }
    }
}
