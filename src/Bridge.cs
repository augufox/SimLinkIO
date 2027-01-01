using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyVersion("0.5.0.0")]

namespace SimLinkIO
{
    public enum Result
    {
        Pending = 0, Success = 1, Busy = -1, Invalid = -2, QueueFailed = -3,
        Stale = -4, TimedOut = -5, OpenFailed = -6, WriteFailed = -7,
        ReadFailed = -8, DeleteFailed = -9, NativeMissing = -10,
        CallFailed = -12, WrongArchitecture = -13, UnexpectedReply = -14,
        NotFound = -15, AccessDenied = -16, SharingViolation = -17, TooLarge = -18,
        NotEmpty = -19, BadEncoding = -20, PathUnavailable = -21, Cancelled = -22,
        AlreadyExists = -23, AmbiguousPath = -24, NotReady = -25
    }

    // One process-lifetime mailbox shared by all clients of this assembly.
    public static class Bridge
    {
        private const int Alignment = 1024 * 1024;
        public const int MaxBytes = 4096;
        public const int MaxFileBytes = 8 * 1024 * 1024;
        internal const int MaxPathBytes = 128 * 1024;
        private const int Capacity = MaxFileBytes + MaxPathBytes;
        private const int Operation = 40, PathLength = 44, ResponseLength = 48, NativeError = 52;
        private const int Header = 64;
        private const int Ack = 16, State = 20, Id = 24, Length = 28, Code = 32;
        private const int Idle = 0, Ready = 1, Done = 2;
        private static readonly object Gate = new object();
        private static IntPtr box;
        private static int challenge, serial, current;
        private static long started;

        private static int Read(int offset) { return Marshal.ReadInt32(box, offset); }
        private static void Write(int offset, int value) { Marshal.WriteInt32(box, offset, value); }

        public static Result Ping()
        {
            string detail;
            return Ping(out detail);
        }

        public static Result Ping(out string detail)
        {
            lock (Gate)
            {
                detail = "";
                try
                {
                    if (IntPtr.Size != 4) return Result.WrongArchitecture;
                    if (box == IntPtr.Zero)
                    {
                        // Only aligned addresses can host a mailbox. The allocation stays
                        // alive across world changes, including while a worker finishes.
                        IntPtr raw = Marshal.AllocHGlobal(Alignment + Header + Capacity);
                        int address = unchecked((raw.ToInt32() + Alignment - 1) & -Alignment);
                        box = new IntPtr(address);
                        for (int i = 0; i < Header; i += 4) Write(i, 0);
                        challenge = (int)(DateTime.UtcNow.Ticks & 0x3fffffff) | 1;
                        Write(4, 0x35584F42);
                        Write(8, address);
                        Write(12, challenge);
                        Write(36, Capacity);
                        // Publish only after every field is valid. Never overwrite Ack.
                        Write(0, 0x4F494C53);
                    }
                    int answer = Read(Ack);
                    if (answer == 0) return Result.Pending;
                    if (answer == (challenge ^ 0x534C4905)) return Result.Success;
                    detail = answer.ToString("X8");
                    return Result.UnexpectedReply;
                }
                catch (Exception ex)
                {
                    detail = ex.GetType().Name;
                    return Result.CallFailed;
                }
            }
        }

        public static Result BeginRoundTrip(string text, out int requestId)
        {
            requestId = 0;
            if (string.IsNullOrEmpty(text) || text.Length > MaxBytes) return Result.Invalid;
            byte[] data = Encoding.UTF8.GetBytes(text);
            if (data.Length > MaxBytes) return Result.Invalid;
            return Submit(Command.Probe, new byte[0], data, out requestId);
        }

        internal static Result Submit(Command op, byte[] path, byte[] data, out int requestId)
        {
            requestId = 0;
            if (path.Length > MaxPathBytes || data.Length > MaxFileBytes) return Result.TooLarge;
            lock (Gate)
            {
                Result connection = Ping();
                if (connection != Result.Success) return connection;
                if (Read(State) == Done && (current == 0 || DateTime.UtcNow.Ticks - started > 600000000L))
                {
                    current = 0;
                    Write(State, Idle);
                }
                if (Read(State) != Idle) return Result.Busy;
                serial = serial == int.MaxValue ? 1 : serial + 1;
                int start = box.ToInt32() + Header;
                if (path.Length > 0) Marshal.Copy(path, 0, new IntPtr(start), path.Length);
                if (data.Length > 0) Marshal.Copy(data, 0, new IntPtr(start + path.Length), data.Length);
                Write(Operation, (int)op);
                Write(PathLength, path.Length);
                Write(ResponseLength, 0);
                Write(NativeError, 0);
                Write(Id, serial);
                Write(Length, data.Length);
                Write(Code, 0);
                started = DateTime.UtcNow.Ticks;
                requestId = current = serial;
                Write(State, Ready);
                return Result.Success;
            }
        }

        public static Result Poll(int requestId, out string text)
        {
            byte[] data;
            int error;
            Result result = Receive(requestId, out data, out error);
            text = result == Result.Success ? Encoding.UTF8.GetString(data) : null;
            return result;
        }

        internal static Result Receive(int requestId, out byte[] data, out int error)
        {
            data = null;
            error = 0;
            lock (Gate)
            {
                if (requestId <= 0 || current != requestId) return Result.Stale;
                if (Read(State) != Done)
                {
                    if (DateTime.UtcNow.Ticks - started < 50000000L) return Result.Pending;
                    current = 0;
                    return Result.TimedOut;
                }
                try
                {
                    if (Read(Id) != requestId) return Result.Stale;
                    error = Read(NativeError);
                    Result status = (Result)Read(Code);
                    if (status != Result.Success) return (int)status < 0 ? status : Result.Invalid;
                    int count = Read(ResponseLength);
                    if (count < 0 || count > MaxFileBytes) return Result.Invalid;
                    data = new byte[count];
                    if (count != 0) Marshal.Copy(new IntPtr(box.ToInt32() + Header), data, 0, count);
                    return Result.Success;
                }
                finally
                {
                    current = 0;
                    Write(State, Idle);
                }
            }
        }

        public static void Cancel(int requestId)
        {
            lock (Gate)
            {
                // A cancelled slot remains reserved until the native side is done.
                if (requestId > 0 && current == requestId) current = 0;
            }
        }
    }
}
