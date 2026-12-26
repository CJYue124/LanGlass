using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace LanGlass
{
    // One confirmed file at a time. Never accept a destination path from the network.
    internal sealed class FileLink : IDisposable
    {
        public const int Prefix = 17;
        public const int Chunk = 32768;
        public const long UploadLimit = 2L * 1024 * 1024 * 1024;
        public const long DownloadLimit = 128L * 1024 * 1024;
        private const int Window = 6;
        internal sealed class Job
        {
            public string Id, Name;
            public long Length, Progress;
            public bool Incoming, Accepted;
            public string Summary;
        }

        private readonly object gate = new object();
        private readonly Queue<string> paths = new Queue<string>();
        private readonly Queue<string> pending = new Queue<string>();
        private Job current;
        private string note = "请选择文件，或等待对方发送。";
        private FileStream stream;
        private string temp, destination;
        private bool replace, finalSent, closed;
        private long sent;
        private readonly byte[] chunk = new byte[Prefix+Chunk];
        private int position, total;

        public Job Status()
        {
            lock (gate)
            {
                if (current == null) return new Job { Summary = note };
                return new Job { Id=current.Id, Name=current.Name, Length=current.Length, Progress=current.Progress,
                    Incoming=current.Incoming, Accepted=current.Accepted,
                    Summary=current.Incoming ? "接收文件" : "发送文件  " + position + " / " + total };
            }
        }
        public bool CanWrite
        {
            get { lock (gate) return pending.Count > 0 || CanSend(); }
        }

        private bool CanSend()
        {
            return current != null && !current.Incoming && current.Accepted && !finalSent &&
                   sent - current.Progress < Window * Chunk;
        }

        private static bool ValidId(string value)
        {
            if (value.Length != Prefix-1) return false;
            foreach (char c in value) if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        private static bool ValidName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 230 || name.EndsWith(".") ||
                name.Trim() != name || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            foreach (char c in name) if (Char.GetUnicodeCategory(c) == UnicodeCategory.Format) return false;
            var stem = name.Split('.')[0].Trim().ToUpperInvariant();
            return stem != "CON" && stem != "PRN" && stem != "NUL" && stem != "AUX" &&
                !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        }

        public void Offer(string[] selected)
        {
            lock (gate)
            {
                if (closed || current != null || selected.Length == 0) return;
                total = selected.Length;
                position = 0;
                foreach (var path in selected) paths.Enqueue(path);
                Next();
            }
        }

        private void Next()
        {
            if (paths.Count == 0) return;
            try
            {
                string path = paths.Dequeue();
                string name = Path.GetFileName(path);
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, Chunk, FileOptions.SequentialScan);
                if (stream.Length > DownloadLimit || !ValidName(name))
                {
                    Finish("无法发送，请检查文件名或单文件 128 MB 限制。");
                    return;
                }
                sent = 0;
                finalSent = false;
                position++;
                current = new Job {Id=Guid.NewGuid().ToString("N").Substring(0,16),Name=name,Length=stream.Length};
                Encoding.ASCII.GetBytes("F" + current.Id, 0, Prefix, chunk, 0);
                Reply("offer " + current.Length.ToString(CultureInfo.InvariantCulture) + " " + Uri.EscapeDataString(name));
            }
            catch (IOException) { Finish("无法读取选中的文件。"); }
            catch (UnauthorizedAccessException) { Finish("没有读取文件的权限。"); }
        }

        public void Accept(string id, string path, bool overwrite)
        {
            lock (gate)
            {
                if (closed || current == null || !current.Incoming || current.Id != id || current.Accepted) return;
                try
                {
                    destination = Path.GetFullPath(path);
                    replace = overwrite;
                    string name = Path.Combine(Path.GetDirectoryName(destination), ".langlass-" + Guid.NewGuid().ToString("N") + ".part");
                    stream = new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.None, Chunk);
                    temp = name;
                    current.Accepted = true;
                    Reply("accept");
                }
                catch (IOException) { Fail("无法创建文件，请检查保存位置。"); }
                catch (UnauthorizedAccessException) { Fail("没有写入权限。"); }
                catch (ArgumentException) { Fail("保存位置无效。"); }
            }
        }

        public void Cancel(string id)
        {
            lock (gate)
            {
                if (current == null || current.Id != id) return;
                Reply("cancel");
                Finish("已取消传输。");
            }
        }

        private void Reply(string msg) { pending.Enqueue("file " + current.Id + " " + msg); }
        private void Fail(string message) { Reply("error"); Finish(message); }
        private void Finish(string message, bool more = false)
        {
            if (stream != null)
            {
                try { stream.Dispose(); } catch (IOException) { }
                stream = null;
            }
            if (temp != null)
            {
                try { File.Delete(temp); }
                catch (IOException) { message += " 临时文件未能清理。"; }
                catch (UnauthorizedAccessException) { message += " 临时文件未能清理。"; }
                temp = null;
            }
            current = null;
            note = message;
            if (!more) paths.Clear();
            else Next();
        }

        // Called by the socket thread. All replies and chunks share a single writer.
        public void Pump(ViewSocket socket)
        {
            string message = null;
            int count = 0;
            lock (gate)
            {
                if (closed) return;
                if (pending.Count > 0) message = pending.Dequeue();
                else if (CanSend())
                {
                    if (sent == current.Length)
                    {
                        finalSent = true;
                        message = "file " + current.Id + " end";
                    }
                    else
                    {
                        try
                        {
                            count = stream.Read(chunk, Prefix, (int)Math.Min(Chunk, current.Length-sent));
                            if (count == 0) { Fail("文件读取中断。"); return; }
                            sent += count;
                        }
                        catch (IOException) { Fail("文件读取失败。"); return; }
                    }
                }
            }
            if (message != null) socket.Text(message);
            if (count > 0) socket.Frame(new ArraySegment<byte>(chunk, 0, count+Prefix));
        }

        public void Receive(string message)
        {
            var fields = message.Split(new[] {' '}, 5);
            if (fields.Length < 3 || !ValidId(fields[1])) throw new FormatException();
            string id = fields[1], op = fields[2];
            lock (gate)
            {
                if (closed) return;
                long bytes;
                if (op == "offer")
                {
                    if (current != null) { pending.Enqueue("file " + id + " busy"); return; }
                    if (fields.Length != 5 || !long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out bytes)
                        || bytes > UploadLimit) { pending.Enqueue("file " + id + " error"); return; }
                    string name = Uri.UnescapeDataString(fields[4]);
                    if (!ValidName(name)) { pending.Enqueue("file " + id + " error"); return; }
                    current = new Job { Id = id, Name = name, Length = bytes, Incoming = true };
                    return;
                }
                if (current == null || current.Id != id) return; // late reply to a cancelled job
                if (op == "cancel") { Finish("对方已取消传输。"); return; }
                if (op == "error" || op == "busy") { Finish("对方暂时无法接收。"); return; }
                if (!current.Incoming)
                {
                    if (op == "accept" && !current.Accepted) { current.Accepted = true; return; }
                    if (op == "ack" && fields.Length == 4 && long.TryParse(fields[3], out bytes) &&
                        bytes >= current.Progress && bytes <= sent) { current.Progress = bytes; return; }
                    if (op == "done" && finalSent && current.Progress == current.Length)
                    {
                        Finish("发送完成 · " + current.Name, true);
                        return;
                    }
                }
                else if (op == "end" && current.Accepted && current.Progress == current.Length)
                {
                    try
                    {
                        stream.Flush(true);
                        stream.Dispose();
                        stream = null;
                        // A new file never replaces a destination created by someone
                        // else during transfer. The local save dialog owns overwrite consent.
                        if (replace && File.Exists(destination)) File.Replace(temp, destination, null);
                        else File.Move(temp, destination);
                        temp = null;
                        Reply("done");
                        Finish("已保存 · " + Path.GetFileName(destination));
                    }
                    catch (IOException) { Fail("保存失败，原文件未被替换。"); }
                    catch (UnauthorizedAccessException) { Fail("无法写入选中的位置。"); }
                    return;
                }
                Fail("传输状态不一致，已中止。");
            }
        }

        public void Receive(ArraySegment<byte> data)
        {
            if (data.Count <= Prefix || data.Count > Prefix+Chunk || data.Array[data.Offset] != (byte)'F') throw new FormatException();
            string id = Encoding.ASCII.GetString(data.Array,data.Offset+1,Prefix-1);
            lock (gate)
            {
                if (closed || current == null || !current.Incoming || current.Id != id) return;
                int n = data.Count-Prefix;
                if (!current.Accepted || current.Progress + n > current.Length) { Fail("已拒绝意外文件数据。"); return; }
                try
                {
                    stream.Write(data.Array,data.Offset+Prefix,n);
                    current.Progress += n;
                    Reply("ack " + current.Progress.ToString(CultureInfo.InvariantCulture));
                }
                catch (IOException) { Fail("写入失败，请检查可用空间。"); }
            }
        }

        public void Dispose()
        {
            lock (gate) { closed = true; pending.Clear(); Finish("已断开。"); }
        }
    }
}
