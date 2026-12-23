using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Teleprompter Broadcast Studio")]
[assembly: AssemblyDescription("Ecossistema Profissional de Teleprompter para Estudio de TV (60Hz WebSocket, LERP, NDI, vMix, Companion)")]
[assembly: AssemblyCompany("Broadcast Engineering")]
[assembly: AssemblyProduct("Teleprompter Broadcast Studio Desktop")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace TeleprompterBroadcastStudio
{
    public class StoryItem
    {
        public string id { get; set; }
        public string retranca { get; set; }
        public string bloco { get; set; }
        public string cam { get; set; }
        public string text { get; set; }
    }

    public class PrompterState
    {
        public string storyId { get; set; }
        public double scrollY { get; set; }
        public double speed { get; set; }
        public bool isPaused { get; set; }
        public bool flipH { get; set; }
        public bool flipV { get; set; }
        public string fontFamily { get; set; }
        public int fontSizePx { get; set; }
        public int marginPercent { get; set; }
        public int cueLinePercent { get; set; }
        public bool alphaMode { get; set; }
        public string text { get; set; }
    }

    public class WsClient
    {
        public TcpClient Tcp;
        public NetworkStream Stream;
        public readonly object WriteLock = new object();

        public WsClient(TcpClient tcp, NetworkStream stream)
        {
            Tcp = tcp;
            Stream = stream;
        }
    }

    public class BroadcastServer
    {
        public int Port { get; private set; }
        private TcpListener _listener;
        private volatile bool _running;
        private readonly List<WsClient> _clients = new List<WsClient>();
        private readonly object _stateLock = new object();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 20 * 1024 * 1024 };

        public List<StoryItem> RundownStories = new List<StoryItem>();
        public PrompterState State = new PrompterState();
        public bool NdiActive = true;
        public string NdiSourceName = "PROMPTER_MASTER_OUT";
        private long _lastOperatorScrollUpdateTicks = 0;
        private System.Threading.Timer _tickTimer;
        private readonly string _baseDir;
        private readonly string _rundownFilePath;

        public event Action<string> OnLog;

        public int ConnectedClientsCount
        {
            get
            {
                lock (_clients)
                {
                    return _clients.Count;
                }
            }
        }

        public BroadcastServer(int port)
        {
            Port = port;
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _rundownFilePath = Path.Combine(_baseDir, "rundown-data.json");
            InitializeDefaultState();
        }

        private void Log(string msg)
        {
            if (OnLog != null)
            {
                try { OnLog(string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg)); } catch { }
            }
        }

        private void InitializeDefaultState()
        {
            if (File.Exists(_rundownFilePath))
            {
                try
                {
                    string raw = File.ReadAllText(_rundownFilePath, Encoding.UTF8);
                    var loaded = _json.Deserialize<List<StoryItem>>(raw);
                    if (loaded != null && loaded.Count > 0)
                    {
                        RundownStories = loaded;
                    }
                }
                catch { }
            }

            if (RundownStories.Count == 0)
            {
                RundownStories = new List<StoryItem>
                {
                    new StoryItem {
                        id = "bloco-01-materia-01",
                        retranca = "ABERTURA / ESCALADA",
                        bloco = "BLOCO 01",
                        cam = "CAM 1",
                        text = "[BOA NOITE]\n\nBEM-VINDOS AO JORNAL DA REDE.\n\n[CORTA CÂMERA 1]\n\nHOJE VAMOS ACOMPANHAR AS PRINCIPAIS NOTÍCIAS DO DIA E OS DESDOBRAMENTOS POLÍTICOS E ECONÔMICOS NO PAÍS.\n\n[CORTA GC - MANCHETE PRINCIPAL]\n\nMAIS DETALHES EM INSTANTES APÓS O INTERVALO COMERCIAL."
                    },
                    new StoryItem {
                        id = "bloco-01-materia-02",
                        retranca = "ECONOMIA - TAXA DE JUROS",
                        bloco = "BLOCO 01",
                        cam = "CAM 2",
                        text = "[CORTA CÂMERA 2]\n\nO COMITÊ DE POLÍTICA MONETÁRIA DIVULGOU HÁ POUCO A NOVA DECISÃO SOBRE A TAXA BÁSICA DE JUROS.\n\n[ENTRA ARTE TELA CHEIA - SELIC]\n\nSEGUNDO OS ANALISTAS DO MERCADO FINANCEIRO, O CENÁRIO DE INFLAÇÃO SEGUE CONTROLADO, MAS EXIGE CAUTELA NOS PRÓXIMOS TRIMESTRES.\n\n[CHAMA VIVO - BRASÍLIA]\n\nVAMOS AO VIVO PARA BRASÍLIA COM MAIS INFORMAÇÕES DIRETO DO MINISTÉRIO DA FAZENDA."
                    },
                    new StoryItem {
                        id = "bloco-01-materia-03",
                        retranca = "PREVISÃO DO TEMPO",
                        bloco = "BLOCO 01",
                        cam = "CAM 3",
                        text = "[CORTA CÂMERA 3 - TELÃO]\n\nUMA FRENTE FRIA AVANÇA PELO SUL E SUDESTE DO PAÍS NESTA QUARTA-FEIRA, TRAZENDO CHUVAS INTENSAS E QUEDA NAS TEMPERATURAS.\n\n[ENTRA MAPA SATÉLITE]\n\nNAS CAPITAIS DO NORDESTE E CENTRO-OESTE, O SOL PREDOMINA E OS ÍNDICES DE UMIDADE RELATIVA DO AR CONTINUAM EM ALERTA."
                    },
                    new StoryItem {
                        id = "bloco-02-materia-01",
                        retranca = "ENCERRAMENTO",
                        bloco = "BLOCO 02",
                        cam = "CAM 1",
                        text = "[CORTA CÂMERA 1 - PLANO GERAL]\n\nO JORNAL DA REDE FICA POR AQUI.\n\nTODAS AS REPORTAGENS DESTA EDIÇÃO JÁ ESTÃO DISPONÍVEIS NO NOSSO PORTAL E NAS REDES SOCIAIS.\n\n[SOBE CRÉDITOS / TRILHA FINAL]\n\nUMA EXCELENTE NOITE A TODOS E ATÉ AMANHÃ."
                    }
                };
            }

            State = new PrompterState
            {
                storyId = RundownStories[0].id,
                scrollY = 0,
                speed = 1.5,
                isPaused = true,
                flipH = false,
                flipV = false,
                fontFamily = "'Segoe UI', 'Roboto', 'Helvetica Neue', Arial, sans-serif",
                fontSizePx = 58,
                marginPercent = 10,
                cueLinePercent = 38,
                alphaMode = false,
                text = RundownStories[0].text
            };
        }

        private void SaveRundownToDisk()
        {
            try
            {
                string json = _json.Serialize(RundownStories);
                File.WriteAllText(_rundownFilePath, json, Encoding.UTF8);
            }
            catch { }
        }

        public bool Start()
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    _listener = new TcpListener(IPAddress.Any, Port);
                    _listener.Start();
                    _running = true;
                    break;
                }
                catch
                {
                    Port++;
                }
            }

            if (!_running) return false;

            Thread acceptThread = new Thread(AcceptLoop) { IsBackground = true };
            acceptThread.Start();

            // Tick de sincronização a 60 Hz (16ms)
            _tickTimer = new System.Threading.Timer(Tick60Hz, null, 16, 16);
            Log(string.Format("Servidor Broadcast 60Hz iniciado na porta {0}", Port));
            return true;
        }

        public void Stop()
        {
            _running = false;
            try { if (_tickTimer != null) _tickTimer.Dispose(); } catch { }
            try { if (_listener != null) _listener.Stop(); } catch { }

            lock (_clients)
            {
                foreach (var c in _clients)
                {
                    try { c.Tcp.Close(); } catch { }
                }
                _clients.Clear();
            }
        }

        private long NowUnixMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        private void Tick60Hz(object stateObj)
        {
            if (!_running) return;

            Dictionary<string, object> syncPayload;
            lock (_stateLock)
            {
                long elapsedMs = (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastOperatorScrollUpdateTicks)) / TimeSpan.TicksPerMillisecond;
                if (!State.isPaused && elapsedMs > 40)
                {
                    State.scrollY = Math.Max(0, Math.Round(State.scrollY + State.speed, 2));
                }

                syncPayload = new Dictionary<string, object>
                {
                    { "storyId", State.storyId },
                    { "scrollY", State.scrollY },
                    { "speed", State.speed },
                    { "isPaused", State.isPaused }
                };
            }

            Broadcast("SYNC_STATE", syncPayload);
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    client.NoDelay = true;
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleClient(object obj)
        {
            TcpClient tcp = (TcpClient)obj;
            try
            {
                using (NetworkStream stream = tcp.GetStream())
                {
                    string headerBlock = ReadHttpHeaderBlock(stream);
                    if (string.IsNullOrEmpty(headerBlock))
                    {
                        tcp.Close();
                        return;
                    }

                    string[] lines = headerBlock.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) { tcp.Close(); return; }

                    string[] reqLine = lines[0].Split(' ');
                    if (reqLine.Length < 2) { tcp.Close(); return; }

                    string method = reqLine[0].ToUpperInvariant();
                    string rawUrl = reqLine[1];
                    string urlPath = rawUrl;
                    int qIdx = rawUrl.IndexOf('?');
                    if (qIdx >= 0) urlPath = rawUrl.Substring(0, qIdx);

                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0)
                        {
                            string k = lines[i].Substring(0, colon).Trim();
                            string v = lines[i].Substring(colon + 1).Trim();
                            headers[k] = v;
                        }
                    }

                    // Verifica se é upgrade para WebSocket RFC6455
                    string upgradeVal;
                    if (headers.TryGetValue("Upgrade", out upgradeVal) &&
                        upgradeVal.Equals("websocket", StringComparison.OrdinalIgnoreCase))
                    {
                        HandleWebSocketConnection(tcp, stream, headers);
                        return;
                    }

                    // Lê corpo HTTP caso haja Content-Length
                    string bodyStr = "";
                    string contentLenStr;
                    if (headers.TryGetValue("Content-Length", out contentLenStr))
                    {
                        int contentLen;
                        if (int.TryParse(contentLenStr, out contentLen) && contentLen > 0 && contentLen < 10 * 1024 * 1024)
                        {
                            byte[] bodyBytes = ReadExact(stream, contentLen);
                            if (bodyBytes != null)
                            {
                                bodyStr = Encoding.UTF8.GetString(bodyBytes);
                            }
                        }
                    }

                    HandleHttpRequest(stream, method, urlPath, bodyStr);
                }
            }
            catch { }
            finally
            {
                try { tcp.Close(); } catch { }
            }
        }

        private string ReadHttpHeaderBlock(NetworkStream stream)
        {
            MemoryStream ms = new MemoryStream();
            int b;
            int state = 0;
            while (ms.Length < 16384 && (b = stream.ReadByte()) != -1)
            {
                ms.WriteByte((byte)b);
                if (state == 0 && b == '\r') state = 1;
                else if (state == 1 && b == '\n') state = 2;
                else if (state == 2 && b == '\r') state = 3;
                else if (state == 3 && b == '\n')
                {
                    return Encoding.ASCII.GetString(ms.ToArray());
                }
                else
                {
                    state = (b == '\r') ? 1 : 0;
                }
            }
            return null;
        }

        private byte[] ReadExact(NetworkStream stream, int count)
        {
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buf, offset, count - offset);
                if (read <= 0) return null;
                offset += read;
            }
            return buf;
        }

        private void HandleWebSocketConnection(TcpClient tcp, NetworkStream stream, Dictionary<string, string> headers)
        {
            string key;
            if (!headers.TryGetValue("Sec-WebSocket-Key", out key) || string.IsNullOrEmpty(key))
            {
                return;
            }

            string accept;
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
                accept = Convert.ToBase64String(hash);
            }

            string handshake =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";

            byte[] handshakeBytes = Encoding.ASCII.GetBytes(handshake);
            stream.Write(handshakeBytes, 0, handshakeBytes.Length);

            var wsClient = new WsClient(tcp, stream);
            lock (_clients)
            {
                _clients.Add(wsClient);
            }
            Log(string.Format("Cliente WebSocket conectado ({0} ativos)", ConnectedClientsCount));

            // Envia INIT_STATE imediatamente
            Dictionary<string, object> initPayload;
            lock (_stateLock)
            {
                initPayload = BuildFullStateDictionary();
                initPayload["rundown"] = RundownStories;
                initPayload["ndi"] = GetNdiStatus();
            }
            SendWsMessage(wsClient, "INIT_STATE", initPayload);

            try
            {
                while (_running && tcp.Connected)
                {
                    byte[] hdr = ReadExact(stream, 2);
                    if (hdr == null) break;

                    int opcode = hdr[0] & 0x0f;
                    if (opcode == 0x08) // Close frame
                    {
                        break;
                    }

                    bool isMasked = (hdr[1] & 0x80) != 0;
                    long payloadLen = hdr[1] & 0x7f;

                    if (payloadLen == 126)
                    {
                        byte[] ext = ReadExact(stream, 2);
                        if (ext == null) break;
                        payloadLen = (ext[0] << 8) | ext[1];
                    }
                    else if (payloadLen == 127)
                    {
                        byte[] ext = ReadExact(stream, 8);
                        if (ext == null) break;
                        payloadLen = 0;
                        for (int i = 0; i < 8; i++)
                        {
                            payloadLen = (payloadLen << 8) | ext[i];
                        }
                    }

                    if (payloadLen > 10 * 1024 * 1024) break;

                    byte[] mask = null;
                    if (isMasked)
                    {
                        mask = ReadExact(stream, 4);
                        if (mask == null) break;
                    }

                    byte[] payload = ReadExact(stream, (int)payloadLen);
                    if (payload == null) break;

                    if (isMasked && mask != null)
                    {
                        for (int i = 0; i < payload.Length; i++)
                        {
                            payload[i] = (byte)(payload[i] ^ mask[i % 4]);
                        }
                    }

                    if (opcode == 0x01) // Text frame
                    {
                        string textMsg = Encoding.UTF8.GetString(payload);
                        HandleIncomingWsMessage(wsClient, textMsg);
                    }
                }
            }
            catch { }
            finally
            {
                lock (_clients)
                {
                    _clients.Remove(wsClient);
                }
                Log(string.Format("Cliente WebSocket desconectado ({0} ativos)", ConnectedClientsCount));
            }
        }

        private void SendWsRawFrame(WsClient client, string str)
        {
            byte[] payload = Encoding.UTF8.GetBytes(str);
            int len = payload.Length;
            byte[] header;

            if (len < 126)
            {
                header = new byte[2];
                header[0] = 0x81;
                header[1] = (byte)len;
            }
            else if (len < 65536)
            {
                header = new byte[4];
                header[0] = 0x81;
                header[1] = 126;
                header[2] = (byte)((len >> 8) & 0xff);
                header[3] = (byte)(len & 0xff);
            }
            else
            {
                header = new byte[10];
                header[0] = 0x81;
                header[1] = 127;
                long l = len;
                for (int i = 9; i >= 2; i--)
                {
                    header[i] = (byte)(l & 0xff);
                    l >>= 8;
                }
            }

            lock (client.WriteLock)
            {
                client.Stream.Write(header, 0, header.Length);
                client.Stream.Write(payload, 0, payload.Length);
            }
        }

        private void SendWsMessage(WsClient client, string type, object payload)
        {
            var envelope = new Dictionary<string, object>
            {
                { "type", type },
                { "timestamp", NowUnixMs() },
                { "payload", payload }
            };
            string json = _json.Serialize(envelope);
            try
            {
                SendWsRawFrame(client, json);
            }
            catch { }
        }

        public void Broadcast(string type, object payload)
        {
            var envelope = new Dictionary<string, object>
            {
                { "type", type },
                { "timestamp", NowUnixMs() },
                { "payload", payload }
            };
            string json = _json.Serialize(envelope);

            WsClient[] snapshot;
            lock (_clients)
            {
                snapshot = _clients.ToArray();
            }

            foreach (var c in snapshot)
            {
                try
                {
                    SendWsRawFrame(c, json);
                }
                catch { }
            }
        }

        private Dictionary<string, object> BuildFullStateDictionary()
        {
            return new Dictionary<string, object>
            {
                { "storyId", State.storyId },
                { "scrollY", State.scrollY },
                { "speed", State.speed },
                { "isPaused", State.isPaused },
                { "flipH", State.flipH },
                { "flipV", State.flipV },
                { "fontFamily", State.fontFamily },
                { "fontSizePx", State.fontSizePx },
                { "marginPercent", State.marginPercent },
                { "cueLinePercent", State.cueLinePercent },
                { "alphaMode", State.alphaMode },
                { "text", State.text }
            };
        }

        private void ApplyDictionaryToState(IDictionary<string, object> dict)
        {
            if (dict == null) return;

            if (dict.ContainsKey("storyId") && dict["storyId"] != null)
                State.storyId = Convert.ToString(dict["storyId"]);

            if (dict.ContainsKey("scrollY") && dict["scrollY"] != null)
            {
                State.scrollY = Math.Max(0, Convert.ToDouble(dict["scrollY"]));
                Interlocked.Exchange(ref _lastOperatorScrollUpdateTicks, DateTime.UtcNow.Ticks);
            }

            if (dict.ContainsKey("speed") && dict["speed"] != null)
                State.speed = Math.Max(0, Math.Min(20, Convert.ToDouble(dict["speed"])));

            if (dict.ContainsKey("isPaused") && dict["isPaused"] != null)
                State.isPaused = Convert.ToBoolean(dict["isPaused"]);

            if (dict.ContainsKey("flipH") && dict["flipH"] != null)
                State.flipH = Convert.ToBoolean(dict["flipH"]);

            if (dict.ContainsKey("flipV") && dict["flipV"] != null)
                State.flipV = Convert.ToBoolean(dict["flipV"]);

            if (dict.ContainsKey("fontFamily") && dict["fontFamily"] != null)
                State.fontFamily = Convert.ToString(dict["fontFamily"]);

            if (dict.ContainsKey("fontSizePx") && dict["fontSizePx"] != null)
                State.fontSizePx = Convert.ToInt32(dict["fontSizePx"]);

            if (dict.ContainsKey("marginPercent") && dict["marginPercent"] != null)
                State.marginPercent = Convert.ToInt32(dict["marginPercent"]);

            if (dict.ContainsKey("cueLinePercent") && dict["cueLinePercent"] != null)
                State.cueLinePercent = Convert.ToInt32(dict["cueLinePercent"]);

            if (dict.ContainsKey("alphaMode") && dict["alphaMode"] != null)
                State.alphaMode = Convert.ToBoolean(dict["alphaMode"]);

            if (dict.ContainsKey("text") && dict["text"] != null)
            {
                State.text = Convert.ToString(dict["text"]);
                var story = RundownStories.Find(s => s.id == State.storyId);
                if (story != null)
                {
                    story.text = State.text;
                    SaveRundownToDisk();
                }
            }
        }

        private void HandleIncomingWsMessage(WsClient client, string rawJson)
        {
            try
            {
                var msg = _json.Deserialize<Dictionary<string, object>>(rawJson);
                if (msg == null || !msg.ContainsKey("type")) return;

                string type = Convert.ToString(msg["type"]);
                var payload = msg.ContainsKey("payload") ? msg["payload"] as IDictionary<string, object> : null;

                if (type == "UPDATE_STATE")
                {
                    Dictionary<string, object> stateCopy;
                    lock (_stateLock)
                    {
                        ApplyDictionaryToState(payload);
                        stateCopy = BuildFullStateDictionary();
                    }
                    Broadcast("SYNC_STATE", stateCopy);
                }
                else if (type == "UPDATE_CONFIG")
                {
                    Dictionary<string, object> stateCopy;
                    lock (_stateLock)
                    {
                        ApplyDictionaryToState(payload);
                        stateCopy = BuildFullStateDictionary();
                    }
                    Broadcast("UPDATE_CONFIG", stateCopy);
                }
                else if (type == "PROMPTER_VIEWPORT" && payload != null)
                {
                    Broadcast("PROMPTER_VIEWPORT", payload);
                }
                else if (type == "PROMPTER_ACK" && payload != null)
                {
                    Broadcast("PROMPTER_ACK", payload);
                }
                else if (type == "PING_CHECK")
                {
                    object clientTs = msg.ContainsKey("timestamp") ? msg["timestamp"] : NowUnixMs();
                    var pong = new Dictionary<string, object>
                    {
                        { "type", "PONG_CHECK" },
                        { "timestamp", NowUnixMs() },
                        { "clientTimestamp", clientTs }
                    };
                    SendWsRawFrame(client, _json.Serialize(pong));
                }
            }
            catch { }
        }

        private StoryItem SelectStoryById(string storyId, bool resetScroll)
        {
            var found = RundownStories.Find(s => s.id == storyId);
            if (found == null) return null;
            State.storyId = found.id;
            State.text = found.text;
            if (resetScroll) State.scrollY = 0;
            return found;
        }

        private Dictionary<string, object> GetNdiStatus()
        {
            return new Dictionary<string, object>
            {
                { "sourceName", NdiSourceName },
                { "active", NdiActive },
                { "mode", "desktop-gpu-bridge" },
                { "resolution", "1920x1080" },
                { "fps", 60 },
                { "info", "Saida Desktop 60fps pronta (/prompter.html?clean=1&alpha=1)" }
            };
        }

        public void TogglePlayPause()
        {
            bool paused;
            lock (_stateLock)
            {
                State.isPaused = !State.isPaused;
                paused = State.isPaused;
            }
            Broadcast("TRANSPORT_COMMAND", new Dictionary<string, object>
            {
                { "action", "SET_PAUSE" },
                { "isPaused", paused }
            });
            Log(paused ? "Transporte: STANDBY / PAUSA" : "Transporte: NO AR / PLAY");
        }

        private void HandleHttpRequest(NetworkStream stream, string method, string urlPath, string bodyStr)
        {
            if (urlPath == "/")
            {
                string redirect = "HTTP/1.1 302 Found\r\nLocation: /operator.html\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                byte[] rb = Encoding.ASCII.GetBytes(redirect);
                stream.Write(rb, 0, rb.Length);
                return;
            }

            if (urlPath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                Dictionary<string, object> body = null;
                if (!string.IsNullOrWhiteSpace(bodyStr))
                {
                    try { body = _json.Deserialize<Dictionary<string, object>>(bodyStr); } catch { }
                }
                if (body == null) body = new Dictionary<string, object>();

                HandleApiEndpoint(stream, method, urlPath, body);
                return;
            }

            ServeStaticOrEmbeddedFile(stream, urlPath);
        }

        private void HandleApiEndpoint(NetworkStream stream, string method, string urlPath, Dictionary<string, object> body)
        {
            if (method == "GET" && urlPath == "/api/status")
            {
                lock (_stateLock)
                {
                    SendJsonResponse(stream, 200, new Dictionary<string, object>
                    {
                        { "status", "online" },
                        { "connectedClients", ConnectedClientsCount },
                        { "ndi", GetNdiStatus() },
                        { "state", BuildFullStateDictionary() }
                    });
                }
                return;
            }

            if (method == "POST" && urlPath == "/api/transport/play-pause")
            {
                bool paused;
                lock (_stateLock)
                {
                    if (body.ContainsKey("isPaused") && body["isPaused"] != null)
                        State.isPaused = Convert.ToBoolean(body["isPaused"]);
                    else
                        State.isPaused = !State.isPaused;
                    paused = State.isPaused;
                }
                Broadcast("TRANSPORT_COMMAND", new Dictionary<string, object>
                {
                    { "action", "SET_PAUSE" },
                    { "isPaused", paused }
                });
                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "isPaused", paused }
                });
                return;
            }

            if (method == "POST" && urlPath == "/api/transport/speed")
            {
                double spd;
                lock (_stateLock)
                {
                    if (body.ContainsKey("value") && body["value"] != null)
                    {
                        State.speed = Math.Max(0, Math.Min(20, Math.Round(Convert.ToDouble(body["value"]), 2)));
                    }
                    else if (body.ContainsKey("delta") && body["delta"] != null)
                    {
                        State.speed = Math.Max(0, Math.Min(20, Math.Round(State.speed + Convert.ToDouble(body["delta"]), 2)));
                    }
                    spd = State.speed;
                }
                Broadcast("TRANSPORT_COMMAND", new Dictionary<string, object>
                {
                    { "action", "SET_SPEED" },
                    { "speed", spd }
                });
                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "speed", spd }
                });
                return;
            }

            if (method == "POST" && urlPath == "/api/transport/jump")
            {
                string target = body.ContainsKey("target") && body["target"] != null ? Convert.ToString(body["target"]) : null;
                string storyId = body.ContainsKey("storyId") && body["storyId"] != null ? Convert.ToString(body["storyId"]) : null;

                Dictionary<string, object> fullState = null;
                string activeId;
                double scrollY;

                lock (_stateLock)
                {
                    int currentIndex = RundownStories.FindIndex(s => s.id == State.storyId);
                    if (currentIndex < 0) currentIndex = 0;

                    if (target == "top")
                    {
                        State.scrollY = 0;
                    }
                    else if (target == "next" && RundownStories.Count > 0)
                    {
                        int nextIndex = (currentIndex + 1) % RundownStories.Count;
                        SelectStoryById(RundownStories[nextIndex].id, true);
                        fullState = BuildFullStateDictionary();
                    }
                    else if (target == "prev" && RundownStories.Count > 0)
                    {
                        int prevIndex = (currentIndex - 1 + RundownStories.Count) % RundownStories.Count;
                        SelectStoryById(RundownStories[prevIndex].id, true);
                        fullState = BuildFullStateDictionary();
                    }
                    else if (!string.IsNullOrEmpty(storyId))
                    {
                        SelectStoryById(storyId, true);
                        fullState = BuildFullStateDictionary();
                    }

                    activeId = State.storyId;
                    scrollY = State.scrollY;
                }

                if (fullState != null)
                {
                    Broadcast("UPDATE_CONFIG", fullState);
                }

                Broadcast("TRANSPORT_COMMAND", new Dictionary<string, object>
                {
                    { "action", "JUMP" },
                    { "target", target ?? "story" },
                    { "storyId", activeId },
                    { "scrollY", scrollY }
                });

                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "target", target },
                    { "storyId", activeId },
                    { "scrollY", scrollY }
                });
                return;
            }

            if (method == "POST" && urlPath == "/api/config/flip")
            {
                string axis = body.ContainsKey("axis") && body["axis"] != null ? Convert.ToString(body["axis"]) : "";
                bool fh, fv;
                lock (_stateLock)
                {
                    if (axis == "horizontal") State.flipH = !State.flipH;
                    if (axis == "vertical") State.flipV = !State.flipV;
                    fh = State.flipH;
                    fv = State.flipV;
                }
                Broadcast("UPDATE_CONFIG", new Dictionary<string, object>
                {
                    { "flipH", fh },
                    { "flipV", fv }
                });
                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "flipH", fh },
                    { "flipV", fv }
                });
                return;
            }

            if (method == "GET" && urlPath == "/api/rundown")
            {
                lock (_stateLock)
                {
                    SendJsonResponse(stream, 200, new Dictionary<string, object>
                    {
                        { "stories", RundownStories },
                        { "activeStoryId", State.storyId }
                    });
                }
                return;
            }

            if (method == "POST" && urlPath == "/api/rundown")
            {
                StoryItem newStory;
                lock (_stateLock)
                {
                    newStory = new StoryItem
                    {
                        id = body.ContainsKey("id") && body["id"] != null ? Convert.ToString(body["id"]) : ("materia-" + NowUnixMs()),
                        retranca = (body.ContainsKey("retranca") && body["retranca"] != null ? Convert.ToString(body["retranca"]) : "NOVA LAUDA").ToUpperInvariant(),
                        bloco = (body.ContainsKey("bloco") && body["bloco"] != null ? Convert.ToString(body["bloco"]) : "BLOCO 01").ToUpperInvariant(),
                        cam = (body.ContainsKey("cam") && body["cam"] != null ? Convert.ToString(body["cam"]) : "CAM 1").ToUpperInvariant(),
                        text = body.ContainsKey("text") && body["text"] != null ? Convert.ToString(body["text"]) : "[CORTA CÂMERA 1]\n\nDIGITE O TEXTO DA LAUDA AQUI."
                    };
                    RundownStories.Add(newStory);
                    SaveRundownToDisk();
                }

                Broadcast("RUNDOWN_UPDATED", new Dictionary<string, object>
                {
                    { "stories", RundownStories },
                    { "activeStoryId", State.storyId }
                });

                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "story", newStory },
                    { "stories", RundownStories }
                });
                return;
            }

            if (method == "PUT" && urlPath.StartsWith("/api/rundown/"))
            {
                string id = Uri.UnescapeDataString(urlPath.Substring("/api/rundown/".Length));
                StoryItem story;
                Dictionary<string, object> updatedState = null;

                lock (_stateLock)
                {
                    story = RundownStories.Find(s => s.id == id);
                    if (story == null)
                    {
                        SendJsonResponse(stream, 404, new Dictionary<string, object> { { "error", "Lauda nao encontrada" } });
                        return;
                    }

                    if (body.ContainsKey("retranca") && body["retranca"] != null) story.retranca = Convert.ToString(body["retranca"]);
                    if (body.ContainsKey("bloco") && body["bloco"] != null) story.bloco = Convert.ToString(body["bloco"]);
                    if (body.ContainsKey("cam") && body["cam"] != null) story.cam = Convert.ToString(body["cam"]);
                    if (body.ContainsKey("text") && body["text"] != null) story.text = Convert.ToString(body["text"]);

                    if (State.storyId == story.id)
                    {
                        State.text = story.text;
                        updatedState = BuildFullStateDictionary();
                    }
                    SaveRundownToDisk();
                }

                if (updatedState != null)
                {
                    Broadcast("UPDATE_CONFIG", updatedState);
                }

                Broadcast("RUNDOWN_UPDATED", new Dictionary<string, object>
                {
                    { "stories", RundownStories },
                    { "activeStoryId", State.storyId }
                });

                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "story", story },
                    { "stories", RundownStories }
                });
                return;
            }

            if (method == "DELETE" && urlPath.StartsWith("/api/rundown/"))
            {
                string id = Uri.UnescapeDataString(urlPath.Substring("/api/rundown/".Length));
                Dictionary<string, object> updatedState = null;

                lock (_stateLock)
                {
                    int idx = RundownStories.FindIndex(s => s.id == id);
                    if (idx < 0)
                    {
                        SendJsonResponse(stream, 404, new Dictionary<string, object> { { "error", "Bloco/Lauda nao encontrada" } });
                        return;
                    }

                    RundownStories.RemoveAt(idx);

                    if (RundownStories.Count == 0)
                    {
                        RundownStories.Add(new StoryItem
                        {
                            id = "materia-" + NowUnixMs(),
                            retranca = "NOVA LAUDA",
                            bloco = "BLOCO 01",
                            cam = "CAM 1",
                            text = "[CORTA CÂMERA 1]\n\nDIGITE O TEXTO DA LAUDA AQUI."
                        });
                    }

                    if (!RundownStories.Exists(s => s.id == State.storyId))
                    {
                        SelectStoryById(RundownStories[0].id, true);
                        updatedState = BuildFullStateDictionary();
                    }

                    SaveRundownToDisk();
                }

                if (updatedState != null)
                {
                    Broadcast("UPDATE_CONFIG", updatedState);
                }

                Broadcast("RUNDOWN_UPDATED", new Dictionary<string, object>
                {
                    { "stories", RundownStories },
                    { "activeStoryId", State.storyId }
                });

                Log(string.Format("Bloco excluído da escaleta: {0}", id));
                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "stories", RundownStories },
                    { "activeStoryId", State.storyId }
                });
                return;
            }

            if (method == "POST" && urlPath == "/api/rundown/delete")
            {
                Dictionary<string, object> updatedState = null;
                var idsToDelete = new List<string>();

                if (body.ContainsKey("id") && body["id"] != null)
                {
                    idsToDelete.Add(Convert.ToString(body["id"]));
                }
                if (body.ContainsKey("ids") && body["ids"] is System.Collections.IEnumerable)
                {
                    foreach (object item in (System.Collections.IEnumerable)body["ids"])
                    {
                        if (item != null) idsToDelete.Add(Convert.ToString(item));
                    }
                }

                lock (_stateLock)
                {
                    foreach (string delId in idsToDelete)
                    {
                        RundownStories.RemoveAll(s => s.id == delId);
                    }

                    if (RundownStories.Count == 0)
                    {
                        RundownStories.Add(new StoryItem
                        {
                            id = "materia-" + NowUnixMs(),
                            retranca = "NOVA LAUDA",
                            bloco = "BLOCO 01",
                            cam = "CAM 1",
                            text = "[CORTA CÂMERA 1]\n\nDIGITE O TEXTO DA LAUDA AQUI."
                        });
                    }

                    if (!RundownStories.Exists(s => s.id == State.storyId))
                    {
                        SelectStoryById(RundownStories[0].id, true);
                        updatedState = BuildFullStateDictionary();
                    }

                    SaveRundownToDisk();
                }

                if (updatedState != null)
                {
                    Broadcast("UPDATE_CONFIG", updatedState);
                }

                Broadcast("RUNDOWN_UPDATED", new Dictionary<string, object>
                {
                    { "stories", RundownStories },
                    { "activeStoryId", State.storyId }
                });

                Log(string.Format("Excluídos {0} bloco(s) da escaleta", idsToDelete.Count));
                SendJsonResponse(stream, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "stories", RundownStories },
                    { "activeStoryId", State.storyId }
                });
                return;
            }

            if (method == "POST" && urlPath == "/api/window/prompter")
            {
                bool cleanAlpha = body.ContainsKey("cleanAlpha") && body["cleanAlpha"] != null && Convert.ToBoolean(body["cleanAlpha"]);
                string targetUrl = string.Format(
                    "http://localhost:{0}/prompter.html{1}",
                    Port,
                    cleanAlpha ? "?clean=1&alpha=1" : "");

                StudioLauncherForm.LaunchAppWindow(targetUrl, 1920, 1080, true);
                Log("Janela de leitura aberta na 2ª tela: " + targetUrl);
                SendJsonResponse(stream, 200, new Dictionary<string, object> { { "success", true } });
                return;
            }

            if (method == "GET" && urlPath == "/api/ndi/status")
            {
                SendJsonResponse(stream, 200, GetNdiStatus());
                return;
            }

            if (method == "POST" && urlPath == "/api/ndi/toggle")
            {
                if (body.ContainsKey("active") && body["active"] != null)
                    NdiActive = Convert.ToBoolean(body["active"]);
                else
                    NdiActive = !NdiActive;

                var status = GetNdiStatus();
                Broadcast("NDI_STATUS", status);
                SendJsonResponse(stream, 200, status);
                return;
            }

            SendJsonResponse(stream, 404, new Dictionary<string, object> { { "error", "Endpoint nao encontrado" } });
        }

        private void SendJsonResponse(NetworkStream stream, int statusCode, object data)
        {
            string json = _json.Serialize(data);
            byte[] body = Encoding.UTF8.GetBytes(json);
            string statusText = statusCode == 200 ? "OK" : (statusCode == 404 ? "Not Found" : "Error");
            string headers = string.Format(
                "HTTP/1.1 {0} {1}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Content-Length: {2}\r\n" +
                "Connection: close\r\n\r\n",
                statusCode, statusText, body.Length);

            byte[] hdrBytes = Encoding.ASCII.GetBytes(headers);
            stream.Write(hdrBytes, 0, hdrBytes.Length);
            stream.Write(body, 0, body.Length);
        }

        private void ServeStaticOrEmbeddedFile(NetworkStream stream, string urlPath)
        {
            string cleanName = urlPath.TrimStart('/');
            if (string.IsNullOrEmpty(cleanName)) cleanName = "operator.html";

            string diskPath = Path.Combine(_baseDir, "public", cleanName.Replace('/', Path.DirectorySeparatorChar));
            byte[] contentBytes = null;

            if (File.Exists(diskPath))
            {
                try { contentBytes = File.ReadAllBytes(diskPath); } catch { }
            }

            // Fallback para recurso embutido no .EXE (permite distribuir o .EXE sozinho!)
            if (contentBytes == null)
            {
                try
                {
                    Assembly asm = Assembly.GetExecutingAssembly();
                    using (Stream resStream = asm.GetManifestResourceStream(cleanName))
                    {
                        if (resStream != null)
                        {
                            using (MemoryStream ms = new MemoryStream())
                            {
                                resStream.CopyTo(ms);
                                contentBytes = ms.ToArray();
                            }
                        }
                    }
                }
                catch { }
            }

            if (contentBytes == null)
            {
                byte[] nf = Encoding.UTF8.GetBytes("404 Not Found");
                string hdr404 = "HTTP/1.1 404 Not Found\r\nContent-Type: text/plain\r\nContent-Length: " + nf.Length + "\r\nConnection: close\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(hdr404);
                stream.Write(hb, 0, hb.Length);
                stream.Write(nf, 0, nf.Length);
                return;
            }

            string ext = Path.GetExtension(cleanName).ToLowerInvariant();
            string mime = "text/plain; charset=utf-8";
            if (ext == ".html") mime = "text/html; charset=utf-8";
            else if (ext == ".css") mime = "text/css; charset=utf-8";
            else if (ext == ".js") mime = "application/javascript; charset=utf-8";
            else if (ext == ".json") mime = "application/json; charset=utf-8";
            else if (ext == ".ico") mime = "image/x-icon";

            string hdr200 = string.Format(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: {0}\r\n" +
                "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                "Pragma: no-cache\r\n" +
                "Content-Length: {1}\r\n" +
                "Connection: close\r\n\r\n",
                mime, contentBytes.Length);

            byte[] h200 = Encoding.ASCII.GetBytes(hdr200);
            stream.Write(h200, 0, h200.Length);
            stream.Write(contentBytes, 0, contentBytes.Length);
        }
    }

    public class StudioLauncherForm : Form
    {
        private readonly BroadcastServer _server;
        private Panel _tallyBanner;
        private Label _tallyLabel;
        private Label _metricsLabel;
        private Label _lanUrlLabel;
        private Button _btnPlayPause;
        private ListBox _logBox;
        private NotifyIcon _trayIcon;
        private System.Windows.Forms.Timer _uiTimer;

        public StudioLauncherForm(BroadcastServer server)
        {
            _server = server;
            InitializeComponent();
            _server.OnLog += AppendLog;
        }

        private void InitializeComponent()
        {
            Text = "Teleprompter Broadcast Studio — Desktop Master Hub";
            Size = new Size(680, 500);
            MinimumSize = new Size(640, 460);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(9, 13, 22);
            ForeColor = Color.FromArgb(248, 250, 252);
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) Icon = appIcon;
            }
            catch { }

            // Header / Tally Banner
            _tallyBanner = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = Color.FromArgb(17, 24, 39),
                Padding = new Padding(18, 12, 18, 12)
            };

            _tallyLabel = new Label
            {
                Text = "● STANDBY / PAUSA",
                Font = new Font("Segoe UI", 12f, FontStyle.Bold),
                ForeColor = Color.FromArgb(245, 158, 11),
                AutoSize = true,
                Location = new Point(18, 12)
            };

            var subTitle = new Label
            {
                Text = string.Format("MOTOR BROADCAST 60Hz ATIVO  |  PORTA TCP/WS: {0}  |  FONTE: PROMPTER_MASTER_OUT", _server.Port),
                Font = new Font("Consolas", 8.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(148, 163, 184),
                AutoSize = true,
                Location = new Point(20, 38)
            };

            _tallyBanner.Controls.Add(_tallyLabel);
            _tallyBanner.Controls.Add(subTitle);
            Controls.Add(_tallyBanner);

            // Container Principal
            var mainPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(18)
            };

            // Card de Telemetria
            var telemetryCard = new Panel
            {
                Location = new Point(18, 76),
                Size = new Size(626, 68),
                BackColor = Color.FromArgb(17, 24, 39),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _metricsLabel = new Label
            {
                Text = "Velocidade: 1.5x   |   Posição Y: 0 px   |   Clientes Conectados: 0",
                Font = new Font("Consolas", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(56, 189, 248),
                AutoSize = true,
                Location = new Point(14, 12)
            };

            string lanIp = GetPrimaryLanIp();
            _lanUrlLabel = new Label
            {
                Text = string.Format("Rede do Estúdio (Tablets / Monitores / Companion): http://{0}:{1}/prompter.html", lanIp, _server.Port),
                Font = new Font("Consolas", 9f, FontStyle.Regular),
                ForeColor = Color.FromArgb(203, 213, 225),
                AutoSize = true,
                Location = new Point(14, 38)
            };

            telemetryCard.Controls.Add(_metricsLabel);
            telemetryCard.Controls.Add(_lanUrlLabel);
            mainPanel.Controls.Add(telemetryCard);

            // Botões de Janelas Desktop (App Mode)
            int btnY = 158;
            var btnCockpit = CreateStyledButton(
                "🖥  Abrir Master Cockpit (Operador)",
                new Point(18, btnY),
                new Size(305, 48),
                Color.FromArgb(2, 132, 199),
                Color.White
            );
            btnCockpit.Click += (s, e) => LaunchAppWindow(string.Format("http://localhost:{0}/operator.html", _server.Port), 1440, 900, false);

            var btnPrompter = CreateStyledButton(
                "📺  Abrir Prompter View (Estúdio)",
                new Point(339, btnY),
                new Size(305, 48),
                Color.FromArgb(30, 41, 59),
                Color.FromArgb(248, 250, 252)
            );
            btnPrompter.Click += (s, e) => LaunchAppWindow(string.Format("http://localhost:{0}/prompter.html", _server.Port), 1280, 720, true);

            int btnY2 = 216;
            _btnPlayPause = CreateStyledButton(
                "▶  INICIAR LEITURA (PLAY / PAUSE)",
                new Point(18, btnY2),
                new Size(305, 44),
                Color.FromArgb(22, 101, 52),
                Color.FromArgb(134, 239, 172)
            );
            _btnPlayPause.Click += (s, e) =>
            {
                _server.TogglePlayPause();
                RefreshTelemetry();
            };

            var btnNdiClean = CreateStyledButton(
                "✨  Saída Limpa NDI / Alpha (vMix)",
                new Point(339, btnY2),
                new Size(305, 44),
                Color.FromArgb(30, 41, 59),
                Color.FromArgb(56, 189, 248)
            );
            btnNdiClean.Click += (s, e) => LaunchAppWindow(string.Format("http://localhost:{0}/prompter.html?clean=1&alpha=1", _server.Port), 1920, 1080, true);

            mainPanel.Controls.Add(btnCockpit);
            mainPanel.Controls.Add(btnPrompter);
            mainPanel.Controls.Add(_btnPlayPause);
            mainPanel.Controls.Add(btnNdiClean);

            // Log de Eventos do Servidor Broadcast
            var logHeader = new Label
            {
                Text = "LOG DE OPERAÇÃO & TELEMETRIA EM TEMPO REAL:",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                AutoSize = true,
                Location = new Point(18, 274)
            };
            mainPanel.Controls.Add(logHeader);

            _logBox = new ListBox
            {
                Location = new Point(18, 296),
                Size = new Size(626, 145),
                BackColor = Color.FromArgb(6, 9, 17),
                ForeColor = Color.FromArgb(148, 163, 184),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 8.5f),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            mainPanel.Controls.Add(_logBox);

            Controls.Add(mainPanel);

            // Bandeja do Sistema (System Tray)
            var trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Abrir Master Cockpit (Operador)", null, (s, e) => LaunchAppWindow(string.Format("http://localhost:{0}/operator.html", _server.Port), 1440, 900, false));
            trayMenu.Items.Add("Abrir Prompter View (Estúdio)", null, (s, e) => LaunchAppWindow(string.Format("http://localhost:{0}/prompter.html", _server.Port), 1280, 720, true));
            trayMenu.Items.Add("Play / Pause Teleprompter", null, (s, e) => _server.TogglePlayPause());
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Mostrar Painel do Servidor", null, (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
            trayMenu.Items.Add("Encerrar Teleprompter Studio", null, (s, e) => Application.Exit());

            _trayIcon = new NotifyIcon
            {
                Text = "Teleprompter Broadcast Studio (60Hz)",
                Icon = Icon ?? SystemIcons.Application,
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) =>
            {
                Show();
                WindowState = FormWindowState.Normal;
                Activate();
            };

            _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
            _uiTimer.Tick += (s, e) => RefreshTelemetry();
            _uiTimer.Start();

            Shown += (s, e) =>
            {
                AppendLog(string.Format("[{0:HH:mm:ss}] Hub Desktop inicializado em http://localhost:{1}", DateTime.Now, _server.Port));
                AppendLog(string.Format("[{0:HH:mm:ss}] Abrindo Master Cockpit na tela principal...", DateTime.Now));
                LaunchAppWindow(string.Format("http://localhost:{0}/operator.html", _server.Port), 1440, 900, false);

                AppendLog(string.Format("[{0:HH:mm:ss}] Abrindo Tela de Leitura (Prompter) na 2ª tela...", DateTime.Now));
                LaunchAppWindow(string.Format("http://localhost:{0}/prompter.html", _server.Port), 1920, 1080, true);
            };

            FormClosing += (s, e) =>
            {
                _uiTimer.Stop();
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _server.Stop();
            };
        }

        private Button CreateStyledButton(string text, Point location, Size size, Color bg, Color fg)
        {
            var btn = new Button
            {
                Text = text,
                Location = location,
                Size = size,
                BackColor = bg,
                ForeColor = fg,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(51, 65, 85);
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        private void RefreshTelemetry()
        {
            bool paused = _server.State.isPaused;
            double speed = _server.State.speed;
            double scrollY = _server.State.scrollY;
            int clients = _server.ConnectedClientsCount;

            if (paused)
            {
                _tallyLabel.Text = "● STANDBY / PAUSA";
                _tallyLabel.ForeColor = Color.FromArgb(245, 158, 11);
                _btnPlayPause.Text = "▶  INICIAR LEITURA (PLAY)";
                _btnPlayPause.BackColor = Color.FromArgb(22, 101, 52);
                _btnPlayPause.ForeColor = Color.FromArgb(134, 239, 172);
            }
            else
            {
                _tallyLabel.Text = "● NO AR / RODANDO (ON AIR)";
                _tallyLabel.ForeColor = Color.FromArgb(239, 68, 68);
                _btnPlayPause.Text = "⏸  PAUSAR TELEPROMPTER";
                _btnPlayPause.BackColor = Color.FromArgb(153, 27, 27);
                _btnPlayPause.ForeColor = Color.FromArgb(254, 202, 202);
            }

            _metricsLabel.Text = string.Format(
                "Velocidade: {0:0.0}x   |   Posição Y: {1:0} px   |   Lauda: {2}   |   Nós WS: {3}",
                speed, scrollY, _server.State.storyId, clients);
        }

        private void AppendLog(string line)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(AppendLog), line);
                return;
            }
            _logBox.Items.Add(line);
            while (_logBox.Items.Count > 100) _logBox.Items.RemoveAt(0);
            _logBox.TopIndex = _logBox.Items.Count - 1;
        }

        private string GetPrimaryLanIp()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ip.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            return ip.Address.ToString();
                        }
                    }
                }
            }
            catch { }
            return "localhost";
        }

        private static Screen GetTargetSecondScreen()
        {
            Screen[] screens = Screen.AllScreens;
            foreach (Screen scr in screens)
            {
                if (!scr.Primary) return scr;
            }
            return screens.Length > 1 ? screens[1] : Screen.PrimaryScreen;
        }

        public static void LaunchAppWindow(string url, int width, int height, bool preferSecondMonitor)
        {
            try
            {
                string[] browserCandidates = new[]
                {
                    @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                    @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                    @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                    @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
                };

                string browserExe = null;
                foreach (string candidate in browserCandidates)
                {
                    if (File.Exists(candidate))
                    {
                        browserExe = candidate;
                        break;
                    }
                }

                if (browserExe != null)
                {
                    Point pos = new Point(60, 40);
                    int winW = width;
                    int winH = height;
                    string extraFlags = "";

                    Screen[] screens = Screen.AllScreens;
                    if (preferSecondMonitor)
                    {
                        if (screens.Length > 1)
                        {
                            Screen second = GetTargetSecondScreen();
                            pos = second.Bounds.Location;
                            winW = second.Bounds.Width;
                            winH = second.Bounds.Height;
                            extraFlags = " --start-fullscreen";
                        }
                        else
                        {
                            Rectangle work = Screen.PrimaryScreen.WorkingArea;
                            pos = new Point(Math.Max(120, work.Left + 180), Math.Max(60, work.Top + 80));
                            winW = Math.Min(width, work.Width - 200);
                            winH = Math.Min(height, work.Height - 120);
                        }
                    }
                    else
                    {
                        Rectangle work = Screen.PrimaryScreen.WorkingArea;
                        pos = new Point(work.Left + 30, work.Top + 30);
                        winW = Math.Min(width, work.Width - 60);
                        winH = Math.Min(height, work.Height - 60);
                    }

                    // Perfil dedicado garante que o navegador respeite a posição na 2ª tela
                    string profileName = preferSecondMonitor ? "PrompterSecondScreenProfile" : "OperatorCockpitProfile";
                    string profileDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "TeleprompterBroadcastStudio",
                        profileName);

                    string args = string.Format(
                        "--app=\"{0}\" --user-data-dir=\"{1}\" --window-position={2},{3} --window-size={4},{5} --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows{6}",
                        url, profileDir, pos.X, pos.Y, winW, winH, extraFlags);

                    Process.Start(new ProcessStartInfo
                    {
                        FileName = browserExe,
                        Arguments = args,
                        UseShellExecute = false
                    });
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                }
            }
            catch { }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Global\\TeleprompterBroadcastStudio_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    // Se o servidor já estiver aberto, abre o Cockpit na 1ª tela e a Leitura na 2ª tela
                    StudioLauncherForm.LaunchAppWindow("http://localhost:3000/operator.html", 1440, 900, false);
                    StudioLauncherForm.LaunchAppWindow("http://localhost:3000/prompter.html", 1920, 1080, true);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                int port = 3000;
                BroadcastServer server = new BroadcastServer(port);
                if (!server.Start())
                {
                    MessageBox.Show(
                        "Não foi possível iniciar o servidor Broadcast local.",
                        "Teleprompter Broadcast Studio",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                    return;
                }

                Application.Run(new StudioLauncherForm(server));
            }
        }
    }
}

