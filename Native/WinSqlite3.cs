using System;
using System.Runtime.InteropServices;
using System.Text;

namespace CockpitOverlay.Native;

/// <summary>
/// Minimal P/Invoke wrapper over Windows 10/11 built-in winsqlite3.dll.
/// Used in strictly read-only mode in production (and read-write only in isolated unit tests).
/// </summary>
internal static class WinSqlite3
{
    private const string DllName = "winsqlite3.dll";

    public const int SQLITE_OK = 0;
    public const int SQLITE_ROW = 100;
    public const int SQLITE_DONE = 101;
    public const int SQLITE_NULL = 5;

    public const int SQLITE_OPEN_READONLY = 0x00000001;
    public const int SQLITE_OPEN_READWRITE = 0x00000002;
    public const int SQLITE_OPEN_CREATE = 0x00000004;
    public const int SQLITE_OPEN_URI = 0x00000040;
    public const int SQLITE_OPEN_NOMUTEX = 0x00008000;

    private static readonly IntPtr SQLITE_TRANSIENT = new(-1);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filenameUtf8, out IntPtr db, int flags, IntPtr zVfs);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(IntPtr db);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sqlUtf8, int nByte, out IntPtr stmt, IntPtr pzTail);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_reset(IntPtr stmt);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_clear_bindings(IntPtr stmt);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, byte[] sqlUtf8, IntPtr callback, IntPtr arg, out IntPtr errMsg);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr ptr);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int iCol);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_type(IntPtr stmt, int iCol);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_null(IntPtr stmt, int index);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] valueUtf8, int nByte, IntPtr destructor);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_blob(IntPtr stmt, int index, byte[] value, int nByte, IntPtr destructor);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_errmsg(IntPtr db);

    public static byte[] ToNullTerminatedUtf8(string text)
    {
        var byteCount = Encoding.UTF8.GetByteCount(text);
        var buf = new byte[byteCount + 1];
        Encoding.UTF8.GetBytes(text, 0, text.Length, buf, 0);
        return buf;
    }

    public sealed class Database : IDisposable
    {
        private IntPtr handle;

        private Database(IntPtr handle)
        {
            this.handle = handle;
        }

        public static Database? TryOpenReadOnly(string path, int busyTimeoutMs = 1500, bool? hasWal = null)
        {
            // If no -wal file is present on disk, open with immutable=1 URI so SQLite never creates temporary -shm/-wal files
            bool walPresent = hasWal ?? System.IO.File.Exists(path + "-wal");
            byte[] utf8;
            int flags = SQLITE_OPEN_READONLY | SQLITE_OPEN_NOMUTEX;

            if (!walPresent)
            {
                var normalized = System.IO.Path.GetFullPath(path)
                    .Replace('\\', '/')
                    .Replace("%", "%25")
                    .Replace("#", "%23")
                    .Replace("?", "%3f");
                var uri = $"file:///{normalized}?mode=ro&immutable=1";
                utf8 = ToNullTerminatedUtf8(uri);
                flags |= SQLITE_OPEN_URI;
            }
            else
            {
                utf8 = ToNullTerminatedUtf8(path);
            }

            int rc = sqlite3_open_v2(utf8, out var db, flags, IntPtr.Zero);
            if ((rc != SQLITE_OK || db == IntPtr.Zero) && !walPresent)
            {
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
                rc = sqlite3_open_v2(ToNullTerminatedUtf8(path), out db, SQLITE_OPEN_READONLY | SQLITE_OPEN_NOMUTEX, IntPtr.Zero);
            }

            if (rc != SQLITE_OK || db == IntPtr.Zero)
            {
                if (db != IntPtr.Zero)
                    sqlite3_close_v2(db);
                return null;
            }

            sqlite3_busy_timeout(db, busyTimeoutMs);
            return new Database(db);
        }

        public static Database OpenReadWriteCreate(string path)
        {
            var utf8 = ToNullTerminatedUtf8(path);
            int rc = sqlite3_open_v2(utf8, out var db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_NOMUTEX, IntPtr.Zero);
            if (rc != SQLITE_OK || db == IntPtr.Zero)
            {
                var err = db != IntPtr.Zero ? GetErrorMessage(db) : $"rc={rc}";
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
                throw new InvalidOperationException($"Не удалось создать SQLite БД '{path}': {err}");
            }

            sqlite3_busy_timeout(db, 1500);
            return new Database(db);
        }

        public Statement? TryPrepare(string sql)
        {
            if (handle == IntPtr.Zero) return null;
            var utf8 = ToNullTerminatedUtf8(sql);
            int rc = sqlite3_prepare_v2(handle, utf8, utf8.Length - 1, out var stmt, IntPtr.Zero);
            if (rc != SQLITE_OK || stmt == IntPtr.Zero)
            {
                if (stmt != IntPtr.Zero)
                    sqlite3_finalize(stmt);
                return null;
            }

            return new Statement(stmt);
        }

        public Statement Prepare(string sql)
        {
            var st = TryPrepare(sql);
            if (st is null)
                throw new InvalidOperationException($"Ошибка подготовки SQL '{sql}': {GetErrorMessage(handle)}");
            return st;
        }

        public void Execute(string sql)
        {
            var utf8 = ToNullTerminatedUtf8(sql);
            int rc = sqlite3_exec(handle, utf8, IntPtr.Zero, IntPtr.Zero, out var errPtr);
            if (rc != SQLITE_OK)
            {
                var msg = errPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(errPtr) : GetErrorMessage(handle);
                if (errPtr != IntPtr.Zero) sqlite3_free(errPtr);
                throw new InvalidOperationException($"SQLite exec error: {msg}");
            }
        }

        private static string GetErrorMessage(IntPtr db)
        {
            var p = sqlite3_errmsg(db);
            return p != IntPtr.Zero ? Marshal.PtrToStringUTF8(p) ?? "unknown" : "unknown";
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero)
            {
                sqlite3_close_v2(handle);
                handle = IntPtr.Zero;
            }
        }
    }

    public sealed class Statement : IDisposable
    {
        private IntPtr stmt;

        internal Statement(IntPtr stmt)
        {
            this.stmt = stmt;
        }

        public bool Step() => stmt != IntPtr.Zero && sqlite3_step(stmt) == SQLITE_ROW;

        public void StepDone()
        {
            int rc = sqlite3_step(stmt);
            if (rc != SQLITE_DONE && rc != SQLITE_ROW)
                throw new InvalidOperationException($"SQLite step failed: rc={rc}");
        }

        public void Reset()
        {
            if (stmt == IntPtr.Zero) return;
            sqlite3_reset(stmt);
            sqlite3_clear_bindings(stmt);
        }

        public bool IsNull(int col) => stmt == IntPtr.Zero || sqlite3_column_type(stmt, col) == SQLITE_NULL;

        public long GetInt64(int col) => sqlite3_column_int64(stmt, col);

        public long? GetNullableInt64(int col) => IsNull(col) ? null : sqlite3_column_int64(stmt, col);

        public string GetString(int col)
        {
            var ptr = sqlite3_column_text(stmt, col);
            if (ptr == IntPtr.Zero) return string.Empty;
            int len = sqlite3_column_bytes(stmt, col);
            if (len <= 0) return string.Empty;
            unsafe
            {
                return Encoding.UTF8.GetString((byte*)ptr, len);
            }
        }

        public unsafe ReadOnlySpan<byte> GetBlobSpan(int col)
        {
            var ptr = sqlite3_column_blob(stmt, col);
            if (ptr == IntPtr.Zero) return ReadOnlySpan<byte>.Empty;
            int len = sqlite3_column_bytes(stmt, col);
            return len <= 0 ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>((void*)ptr, len);
        }

        public void BindInt64(int index1Based, long value) => sqlite3_bind_int64(stmt, index1Based, value);

        public void BindNull(int index1Based) => sqlite3_bind_null(stmt, index1Based);

        public void BindText(int index1Based, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            sqlite3_bind_text(stmt, index1Based, bytes, bytes.Length, SQLITE_TRANSIENT);
        }

        public void BindBlob(int index1Based, byte[] value)
        {
            sqlite3_bind_blob(stmt, index1Based, value, value.Length, SQLITE_TRANSIENT);
        }

        public void Dispose()
        {
            if (stmt != IntPtr.Zero)
            {
                sqlite3_finalize(stmt);
                stmt = IntPtr.Zero;
            }
        }
    }
}
