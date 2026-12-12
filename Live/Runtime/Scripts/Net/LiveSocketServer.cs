using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Oxipital.Live
{
    /// <summary>
    /// A buffer shared by every client a message is broadcast to, recycled when the last send is done.
    /// </summary>
    public sealed class LiveBuffer
    {
        static readonly ConcurrentBag<LiveBuffer> pool = new ConcurrentBag<LiveBuffer>();
        const int PooledSize = 64 * 1024;

        public byte[] data;
        public int length;
        public bool binary;
        int refCount;

        public static LiveBuffer Rent(int size)
        {
            if (size <= PooledSize && pool.TryTake(out LiveBuffer b))
            {
                b.length = 0;
                b.refCount = 1;
                return b;
            }
            return new LiveBuffer { data = new byte[Math.Max(size, PooledSize)], refCount = 1 };
        }

        public void AddRef() => Interlocked.Increment(ref refCount);

        public void Release()
        {
            if (Interlocked.Decrement(ref refCount) == 0 && data.Length == PooledSize) pool.Add(this);
        }
    }

    /// <summary>A plain HTTP GET request waiting for the main thread's answer.</summary>
    public sealed class LiveHttpRequest
    {
        public string path;   // without the query
        public string query;  // after '?', null when none
        public string responseBody;
        public string contentType = "application/json";
        public int status = 200;
        public readonly ManualResetEventSlim done = new ManualResetEventSlim(false);
    }

    /// <summary>
    /// Minimal HTTP + WebSocket server (RFC 6455) on System.Net.Sockets: no dependency. Sockets run on background
    /// threads; the main thread reads incoming text through TryDequeue and sends with Send / Broadcast, which only
    /// queue a pooled buffer.
    /// </summary>
    public sealed class LiveSocketServer
    {
        public sealed class Client
        {
            public int id;
            public string remote;
            internal TcpClient tcp;
            internal Stream stream;
            internal readonly BlockingCollection<LiveBuffer> sendQueue = new BlockingCollection<LiveBuffer>();
            internal volatile bool open = true;
            public bool IsOpen => open;
            /// <summary>Owned by the main thread (listen filters, stream rate...).</summary>
            public object state;
        }

        public struct Incoming
        {
            public Client client;
            public string text;     // null for connect / disconnect events
            public bool connected;  // event: client opened (true) or closed (false) when text is null
        }

        const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        const int MaxMessage = 16 * 1024 * 1024;

        TcpListener listener;
        Thread acceptThread;
        volatile bool running;
        int nextId;

        readonly ConcurrentQueue<Incoming> incoming = new ConcurrentQueue<Incoming>();
        readonly ConcurrentQueue<LiveHttpRequest> httpRequests = new ConcurrentQueue<LiveHttpRequest>();
        readonly List<Client> clients = new List<Client>();
        public Action<string> log;

        public int Port { get; private set; }
        public bool Running => running;

        public void Start(int port)
        {
            Port = port;
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            running = true;
            acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "Oxipital Live accept" };
            acceptThread.Start();
        }

        public void Stop()
        {
            running = false;
            try { listener?.Stop(); } catch (Exception) { }
            lock (clients)
            {
                foreach (Client c in clients) Close(c);
                clients.Clear();
            }
        }

        public bool TryDequeue(out Incoming message) => incoming.TryDequeue(out message);
        public bool TryDequeueHttp(out LiveHttpRequest request) => httpRequests.TryDequeue(out request);

        /// <summary>Copies the open clients into the list (main thread), without allocation.</summary>
        public void GetClients(List<Client> result)
        {
            result.Clear();
            lock (clients)
                foreach (Client c in clients) if (c.open) result.Add(c);
        }

        /// <summary>Queues a buffer for one client. The caller keeps its own reference and releases it.</summary>
        public void Send(Client client, LiveBuffer buffer)
        {
            if (!client.open) return;
            buffer.AddRef();
            try { client.sendQueue.Add(buffer); }
            catch (InvalidOperationException) { buffer.Release(); }
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient tcp;
                try { tcp = listener.AcceptTcpClient(); }
                catch (Exception) { if (!running) return; continue; }
                tcp.NoDelay = true;
                var thread = new Thread(() => ClientLoop(tcp)) { IsBackground = true, Name = "Oxipital Live client" };
                thread.Start();
            }
        }

        void ClientLoop(TcpClient tcp)
        {
            Stream stream = tcp.GetStream();
            Client client = null;
            try
            {
                Dictionary<string, string> headers = ReadHttpHeaders(stream, out string method, out string target);
                if (headers == null) { tcp.Close(); return; }

                if (headers.TryGetValue("upgrade", out string upgrade) && upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase)
                    && headers.TryGetValue("sec-websocket-key", out string key))
                {
                    string accept;
                    using (SHA1 sha1 = SHA1.Create())
                        accept = Convert.ToBase64String(sha1.ComputeHash(Encoding.ASCII.GetBytes(key.Trim() + WebSocketGuid)));
                    byte[] response = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
                    stream.Write(response, 0, response.Length);

                    client = new Client { id = Interlocked.Increment(ref nextId), tcp = tcp, stream = stream, remote = tcp.Client.RemoteEndPoint?.ToString() };
                    lock (clients) clients.Add(client);
                    var sender = new Thread(() => SendLoop(client)) { IsBackground = true, Name = "Oxipital Live send" };
                    sender.Start();
                    incoming.Enqueue(new Incoming { client = client, connected = true });
                    ReadFrames(client);
                }
                else
                {
                    AnswerHttp(stream, method, target);
                    tcp.Close();
                }
            }
            catch (Exception e)
            {
                if (running && client == null) log?.Invoke("HTTP: " + e.Message);
            }
            finally
            {
                if (client != null)
                {
                    Close(client);
                    lock (clients) clients.Remove(client);
                    incoming.Enqueue(new Incoming { client = client, connected = false });
                }
            }
        }

        static Dictionary<string, string> ReadHttpHeaders(Stream stream, out string method, out string target)
        {
            method = target = null;
            var bytes = new List<byte>(1024);
            int b;
            while ((b = stream.ReadByte()) >= 0)
            {
                bytes.Add((byte)b);
                int n = bytes.Count;
                if (n >= 4 && bytes[n - 1] == '\n' && bytes[n - 2] == '\r' && bytes[n - 3] == '\n' && bytes[n - 4] == '\r') break;
                if (n > 32 * 1024) return null;
            }
            if (b < 0) return null;
            string[] lines = Encoding.ASCII.GetString(bytes.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            method = first[0];
            target = first[1];
            var headers = new Dictionary<string, string>();
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0) headers[lines[i].Substring(0, colon).Trim().ToLowerInvariant()] = lines[i].Substring(colon + 1).Trim();
            }
            return headers;
        }

        void AnswerHttp(Stream stream, string method, string target)
        {
            var request = new LiveHttpRequest();
            if (method == "OPTIONS")
            {
                request.responseBody = "";
                request.status = 204;
            }
            else
            {
                int q = target.IndexOf('?');
                request.path = Uri.UnescapeDataString(q >= 0 ? target.Substring(0, q) : target);
                request.query = q >= 0 ? target.Substring(q + 1) : null;
                httpRequests.Enqueue(request);
                if (!request.done.Wait(3000))
                {
                    request.status = 503;
                    request.responseBody = "{\"error\":\"Unity did not answer (paused or not in Play mode)\"}";
                }
            }
            byte[] body = Encoding.UTF8.GetBytes(request.responseBody ?? "");
            string statusText = request.status == 200 ? "OK" : request.status == 204 ? "No Content" : request.status == 404 ? "Not Found" : "Error";
            byte[] head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + request.status + " " + statusText + "\r\n" +
                "Content-Type: " + request.contentType + "; charset=utf-8\r\n" +
                "Content-Length: " + body.Length + "\r\n" +
                "Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Headers: *\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        void ReadFrames(Client client)
        {
            Stream s = client.stream;
            byte[] header = new byte[14];
            var message = new MemoryStream();
            int messageOpcode = 0;
            byte[] payload = new byte[4096];

            while (client.open && running)
            {
                if (!ReadExactly(s, header, 0, 2)) return;
                bool fin = (header[0] & 0x80) != 0;
                int opcode = header[0] & 0x0F;
                bool masked = (header[1] & 0x80) != 0;
                long len = header[1] & 0x7F;
                if (len == 126)
                {
                    if (!ReadExactly(s, header, 2, 2)) return;
                    len = (header[2] << 8) | header[3];
                }
                else if (len == 127)
                {
                    if (!ReadExactly(s, header, 2, 8)) return;
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | header[2 + i];
                }
                if (len > MaxMessage) return;
                byte[] mask = null;
                if (masked)
                {
                    mask = new byte[4];
                    if (!ReadExactly(s, mask, 0, 4)) return;
                }
                if (payload.Length < len) payload = new byte[len];
                if (!ReadExactly(s, payload, 0, (int)len)) return;
                if (masked) for (int i = 0; i < len; i++) payload[i] ^= mask[i & 3];

                switch (opcode)
                {
                    case 0x8: // close
                        return;
                    case 0x9: // ping: answer pong with the same payload
                        LiveBuffer pong = LiveBuffer.Rent((int)len);
                        Array.Copy(payload, pong.data, len);
                        pong.length = (int)len;
                        pong.binary = true;
                        WriteFrame(client, 0xA, pong.data, 0, pong.length);
                        pong.Release();
                        continue;
                    case 0xA: // pong
                        continue;
                    case 0x0: // continuation
                        break;
                    default:
                        messageOpcode = opcode;
                        message.SetLength(0);
                        break;
                }
                message.Write(payload, 0, (int)len);
                if (message.Length > MaxMessage) return;
                if (!fin) continue;
                if (messageOpcode == 0x1)
                    incoming.Enqueue(new Incoming { client = client, text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length) });
                // Binary messages from clients are not used yet
                message.SetLength(0);
            }
        }

        static bool ReadExactly(Stream s, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int n = s.Read(buffer, offset, count);
                if (n <= 0) return false;
                offset += n;
                count -= n;
            }
            return true;
        }

        void SendLoop(Client client)
        {
            try
            {
                foreach (LiveBuffer buffer in client.sendQueue.GetConsumingEnumerable())
                {
                    try
                    {
                        if (client.open) WriteFrame(client, buffer.binary ? 0x2 : 0x1, buffer.data, 0, buffer.length);
                    }
                    catch (Exception)
                    {
                        client.open = false;
                    }
                    finally
                    {
                        buffer.Release();
                    }
                }
            }
            catch (Exception) { }
        }

        // Called from the send thread, and from the read thread for pongs: one lock per client
        static void WriteFrame(Client client, int opcode, byte[] data, int offset, int length)
        {
            byte[] header = new byte[10];
            int h = 2;
            header[0] = (byte)(0x80 | opcode);
            if (length < 126) header[1] = (byte)length;
            else if (length <= 0xFFFF)
            {
                header[1] = 126;
                header[2] = (byte)(length >> 8);
                header[3] = (byte)length;
                h = 4;
            }
            else
            {
                header[1] = 127;
                long l = length;
                for (int i = 0; i < 8; i++) header[2 + i] = (byte)(l >> (56 - 8 * i));
                h = 10;
            }
            lock (client)
            {
                client.stream.Write(header, 0, h);
                client.stream.Write(data, offset, length);
            }
        }

        void Close(Client client)
        {
            client.open = false;
            client.sendQueue.CompleteAdding();
            try { client.tcp?.Close(); } catch (Exception) { }
        }
    }
}
