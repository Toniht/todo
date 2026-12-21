using System.Runtime.InteropServices;
using System.Text.Json;

namespace PersonalPlanner;

internal sealed class SqliteStore : IDisposable
{
    private const int Row = 100;
    private const int Done = 101;
    private static readonly IntPtr CopyText = new(-1);
    private IntPtr database;

    internal SqliteStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const int readWriteAndCreate = 2 | 4;
        try
        {
            Check(Native.Open(path, out database, readWriteAndCreate, IntPtr.Zero), 0);
            Check(Native.BusyTimeout(database, 3000), 0);
            using var statement = Prepare("CREATE TABLE IF NOT EXISTS app_data (name TEXT PRIMARY KEY, value TEXT NOT NULL)");
            Check(Native.Step(statement.Handle), Done);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal T Read<T>(string key, T fallback)
    {
        using var statement = Prepare("SELECT value FROM app_data WHERE name = ?1");
        Bind(statement, 1, key);
        var result = Native.Step(statement.Handle);
        if (result == Done) return fallback;
        Check(result, Row);
        var json = Marshal.PtrToStringUTF8(Native.ColumnText(statement.Handle, 0));
        return JsonSerializer.Deserialize<T>(json!) ?? throw new InvalidDataException($"无法读取 {key} 数据。");
    }

    internal void Write<T>(string key, T value)
    {
        using var statement = Prepare("INSERT INTO app_data (name, value) VALUES (?1, ?2) ON CONFLICT(name) DO UPDATE SET value = excluded.value");
        Bind(statement, 1, key);
        Bind(statement, 2, JsonSerializer.Serialize(value));
        Check(Native.Step(statement.Handle), Done);
    }

    private Statement Prepare(string sql)
    {
        var result = Native.Prepare(database, sql, -1, out var statement, IntPtr.Zero);
        Check(result, 0);
        return new Statement(statement);
    }

    private void Bind(Statement statement, int index, string value) =>
        Check(Native.BindText(statement.Handle, index, value, -1, CopyText), 0);

    private void Check(int result, int expected)
    {
        if (result == expected) return;
        var message = database == IntPtr.Zero ? "无法打开数据库" : Marshal.PtrToStringUTF8(Native.Error(database));
        throw new IOException($"SQLite {result}：{message}");
    }

    public void Dispose()
    {
        if (database == IntPtr.Zero) return;
        Native.Close(database);
        database = IntPtr.Zero;
    }

    private sealed class Statement(IntPtr handle) : IDisposable
    {
        internal IntPtr Handle { get; } = handle;
        public void Dispose() => Native.FinalizeStatement(Handle);
    }

    private static class Native
    {
        private const string Library = "winsqlite3.dll";

        [DllImport(Library, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr db, int flags, IntPtr vfs);

        [DllImport(Library, EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Close(IntPtr db);

        [DllImport(Library, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BusyTimeout(IntPtr db, int milliseconds);

        [DllImport(Library, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Prepare(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int byteCount, out IntPtr statement, IntPtr tail);

        [DllImport(Library, EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BindText(IntPtr statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int byteCount, IntPtr destructor);

        [DllImport(Library, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Step(IntPtr statement);

        [DllImport(Library, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr ColumnText(IntPtr statement, int column);

        [DllImport(Library, EntryPoint = "sqlite3_errmsg", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Error(IntPtr db);

        [DllImport(Library, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int FinalizeStatement(IntPtr statement);
    }
}
