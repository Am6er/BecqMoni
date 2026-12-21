using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;

static partial class BoardProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static string Dir;
    static int _segCounter;
    static int _saveCounter;

    [STAThread]
    static void Main(string[] args)
    {
        Dir = Path.GetFullPath(args[0]);
        if (!Directory.Exists(Dir))
            Directory.CreateDirectory(Dir);

        CheckMac();
        Console.WriteLine("PASS CheckMac");
        CheckLocator();
        Console.WriteLine("PASS CheckLocator");
        CheckClient();
        Console.WriteLine("PASS CheckClient");
        CheckJoin();
        Console.WriteLine("PASS CheckJoin");
        CheckSync();
        Console.WriteLine("PASS CheckSync");
        CheckSd();
        Console.WriteLine("PASS CheckSd");
        CheckCommands();
        Console.WriteLine("PASS CheckCommands");
        CheckWindow();
        Console.WriteLine("PASS CheckWindow");
        CheckReview45();
        Console.WriteLine("PASS CheckReview45");
    }

    static Type T(string name)
    {
        return typeof(BecquerelMonitor.AtomSpectraRestClient).Assembly.GetType("BecquerelMonitor." + name, true);
    }

    static object Call(object target, string method, params object[] args)
    {
        Type t = target as Type;
        Type type = t != null ? t : target.GetType();
        MethodInfo mi = null;
        foreach (MethodInfo m in type.GetMethods(All))
        {
            if (m.Name == method && m.GetParameters().Length == args.Length)
            {
                if (mi != null)
                    throw new Exception("Ambiguous method: " + method + " with " + args.Length + " params");
                mi = m;
            }
        }
        if (mi == null)
            throw new Exception("Method not found: " + method + " with " + args.Length + " params");
        try
        {
            return mi.Invoke(t != null ? null : target, args);
        }
        catch (TargetInvocationException e)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    static object Get(object target, string member)
    {
        Type t = target as Type;
        if (t != null)
        {
            FieldInfo fi = t.GetField(member, All);
            if (fi != null) return fi.GetValue(null);
            PropertyInfo pi = t.GetProperty(member, All);
            if (pi != null) return pi.GetValue(null);
        }
        else
        {
            Type type = target.GetType();
            FieldInfo fi = type.GetField(member, All);
            if (fi != null) return fi.GetValue(target);
            PropertyInfo pi = type.GetProperty(member, All);
            if (pi != null) return pi.GetValue(target);
        }
        throw new Exception("Member not found: " + member);
    }

    static void Set(object target, string member, object value)
    {
        Type t = target as Type;
        if (t != null)
        {
            FieldInfo fi = t.GetField(member, All);
            if (fi != null) { fi.SetValue(null, value); return; }
            PropertyInfo pi = t.GetProperty(member, All);
            if (pi != null) { pi.SetValue(null, value); return; }
        }
        else
        {
            Type type = target.GetType();
            FieldInfo fi = type.GetField(member, All);
            if (fi != null) { fi.SetValue(target, value); return; }
            PropertyInfo pi = type.GetProperty(member, All);
            if (pi != null) { pi.SetValue(target, value); return; }
        }
        throw new Exception("Member not found: " + member);
    }

    static object New(string type, params object[] args)
    {
        try
        {
            return Activator.CreateInstance(T(type), All, null, args, null);
        }
        catch (TargetInvocationException e)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception(text);
    }

    static string Throws(Action action)
    {
        try
        {
            action();
            return "";
        }
        catch (Exception e)
        {
            return e.GetType().Name + ":" + e.Message;
        }
    }

    static byte[] Segment(uint session, uint first, int rows, bool closed = true, int channels = 1024, uint extra = 0, string cal = "1.5,0.25", long endShift = 0, string serial = null, bool pressure = false, bool v8 = false)
    {
        int n = Interlocked.Increment(ref _segCounter);
        string path = Path.Combine(Dir, "seg" + n + ".aswf");
        string device = serial == null ? "" : ",\"serial\":\"" + serial + "\"";
        string metadata = "{\"kind\":\"segment\",\"source\":\"native\",\"calibration\":[" + cal + "]" + device + "}";
        Aswf.AswfWriter writer = v8 ? Aswf.AswfWriter.CreateAppendOnlyV8(path, channels, metadata)
                                    : Aswf.AswfWriter.CreateAppendOnly(path, channels, metadata);
        for (int i = 0; i < rows; i++)
        {
            uint[] counts = new uint[channels];
            counts[7] = first + (uint)i + 1u + extra;
            counts[channels - 1] = 1;
            Aswf.Spectrum row = new Aswf.Spectrum
            {
                Session = session,
                Sequence = first + (uint)i,
                DurationUs = 5000000,
                EndTicks = (long)(first + (uint)i + 1u) * 50000000L + endShift,
                Counts = counts
            };
            if (pressure && i == rows - 1) row.Fields.Add(18, BitConverter.GetBytes(760f));
            writer.Write(row);
        }
        if (closed) writer.Complete();
        writer.Dispose();
        return File.ReadAllBytes(path);
    }

    static string Save(byte[] data)
    {
        int n = Interlocked.Increment(ref _saveCounter);
        string path = Path.Combine(Dir, "save" + n + ".bin");
        File.WriteAllBytes(path, data);
        return path;
    }

    sealed class Reply
    {
        public int Status = 200;
        public byte[] Body = new byte[0];
        public int Cut;
    }

    static Reply Json(string text)
    {
        return new Reply { Body = Encoding.UTF8.GetBytes(text) };
    }

    sealed class Board : IDisposable
    {
        readonly TcpListener _listener;
        readonly Thread _thread;
        readonly object _lock = new object();
        readonly List<string> _requests = new List<string>();
        volatile bool _stop;

        public int Port { get; private set; }
        public Func<string, Reply> Handler;

        public Board()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Start();
        }

        void Loop()
        {
            while (!_stop)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    return;
                }
                try
                {
                    Handle(client);
                }
                catch
                {
                    // swallow per-connection exceptions
                }
                finally
                {
                    if (client != null)
                    {
                        try { client.Close(); } catch { }
                    }
                }
            }
        }

        void Handle(TcpClient client)
        {
            NetworkStream ns = client.GetStream();
            string requestLine = "";
            int length = 0;
            string line;
            while ((line = ReadLine(ns)) != null)
            {
                if (line.Length == 0)
                    break;
                if (requestLine.Length == 0)
                    requestLine = line;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line.Substring(15));
            }
            string body = "";
            while (body.Length < length)
                body += (char)ns.ReadByte();
            string[] parts = requestLine.Split(' ');
            string method = parts[0];
            string path = parts[1];

            lock (_lock)
            {
                _requests.Add(method + " " + path + (body.Length > 0 ? " " + body : ""));
            }

            Reply reply = Handler(path);
            string headers = "HTTP/1.1 " + reply.Status + " X\r\n" +
                "Content-Type: application/octet-stream\r\n" +
                "Content-Length: " + reply.Body.Length + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(headers);
            ns.Write(hb, 0, hb.Length);
            ns.Flush();

            int toSend = reply.Cut > 0 ? Math.Min(reply.Cut, reply.Body.Length) : reply.Body.Length;
            if (toSend > 0)
            {
                ns.Write(reply.Body, 0, toSend);
                ns.Flush();
            }
        }

        static string ReadLine(NetworkStream ns)
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                int b = ns.ReadByte();
                if (b == -1)
                    return sb.Length > 0 ? sb.ToString() : null;
                if (b == '\n')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] == '\r')
                        sb.Length--;
                    return sb.ToString();
                }
                sb.Append((char)b);
            }
        }

        public string[] Log()
        {
            lock (_lock)
            {
                return new List<string>(_requests).ToArray();
            }
        }

        public void Dispose()
        {
            _stop = true;
            _listener.Stop();
        }
    }

    static BecquerelMonitor.AtomSpectraRestClient Client(Board board)
    {
        return new BecquerelMonitor.AtomSpectraRestClient("127.0.0.1", board.Port) { UseSystemProxy = false };
    }
}
