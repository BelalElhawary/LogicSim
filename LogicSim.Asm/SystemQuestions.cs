using System.Runtime.InteropServices;

namespace LogicSim.Asm;

/// <summary>Windows' own dialogs for files and for yes or no.</summary>
internal sealed partial class SystemQuestions : IQuestions
{
    private const int PathLength = 32_768;

    /// <summary>The window they belong to, once there is one.</summary>
    public nint Owner { get; set; }

    /// <summary>One is open. Windows goes on delivering messages to our window meanwhile, such as one to close.</summary>
    public bool Asking { get; private set; }

    private T While<T>(Func<T> asking)
    {
        Asking = true;
        try { return asking(); }
        finally { Asking = false; }
    }

    private int Box(string text, uint type) => While(() => MessageBox(Owner, text, "LogicSim Assembler", type));

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct OpenFileName
    {
        public int Size;
        public nint Owner, Instance;
        public char* Filter, CustomFilter;
        public int CustomFilterLength, FilterIndex;
        public char* File;
        public int FileLength;
        public char* FileTitle;
        public int FileTitleLength;
        public char* InitialFolder, Title;
        public int Flags;
        public short FileOffset, FileExtension;
        public char* DefaultExtension;
        public nint CustomData, Hook;
        public char* Template;
        public nint Reserved;
        public int ReservedNumber, FlagsEx;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW")]
    private static unsafe partial int GetOpenFileName(OpenFileName* what);

    [LibraryImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW")]
    private static unsafe partial int GetSaveFileName(OpenFileName* what);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);

    private unsafe string? AskFile(bool saving, string title, string kind, string? folder, string name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const int hideReadOnly = 0x4, askBeforeReplacing = 0x2, keepFolder = 0x8, folderMustExist = 0x800, fileMustExist = 0x1000, explorer = 0x80000;
        var filter = kind == "asm" ? "Programs (*.asm)\0*.asm\0All files\0*.*\0\0" : "CPU files (*.json)\0*.json\0All files\0*.*\0\0";
        var file = new char[PathLength];
        name.CopyTo(0, file, 0, Math.Min(name.Length, PathLength - 1));
        fixed (char* filterAt = filter, fileAt = file, titleAt = title, folderAt = folder, kindAt = kind)
        {
            var what = new OpenFileName
            {
                Size = sizeof(OpenFileName),
                Owner = Owner,
                Filter = filterAt,
                FilterIndex = 1,
                File = fileAt,
                FileLength = PathLength,
                InitialFolder = folderAt,
                Title = titleAt,
                DefaultExtension = kindAt,
                Flags = hideReadOnly | keepFolder | folderMustExist | explorer | (saving ? askBeforeReplacing : fileMustExist),
            };
            if ((saving ? GetSaveFileName(&what) : GetOpenFileName(&what)) == 0) return null;
        }
        return new string(file, 0, Array.IndexOf(file, '\0'));
    }

    public string? AskOpen(string title, string kind, string? folder) => While(() => AskFile(false, title, kind, folder, ""));

    public string? AskSave(string title, string kind, string suggested) =>
        While(() => AskFile(true, title, kind, Path.GetDirectoryName(suggested) is { Length: > 0 } folder ? folder : null, Path.GetFileName(suggested)));

    public bool? AskKeep(string text)
    {
        if (!OperatingSystem.IsWindows()) return true;
        return Box(text, 0x3 | 0x30) switch { 6 => true, 7 => false, _ => null };
    }

    public bool AskSure(string text) => !OperatingSystem.IsWindows() || Box(text, 0x4 | 0x30 | 0x100) == 6;

    public void Tell(string text)
    {
        if (OperatingSystem.IsWindows()) Box(text, 0x10);
        else Console.Error.WriteLine(text);
    }
}
