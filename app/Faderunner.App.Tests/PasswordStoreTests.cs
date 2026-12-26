using System.Security.Cryptography;
using System.Text;

namespace Faderunner.App.Tests;

/// <summary>The broker's password as it is kept: encrypted by Windows for this user, in a file of its own.</summary>
public sealed class PasswordStoreTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("faderunner-test").FullName;

    private string FilePath => Path.Combine(folder, "kept", "broker-password.bin");

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static bool Holds(byte[] file, byte[] word) => file.AsSpan().IndexOf(word) >= 0;

    [Fact]
    public void A_password_comes_back_and_is_not_in_the_file_as_it_was_typed()
    {
        const string Typed = "correct horse battery staple é";
        var store = new PasswordStore(FilePath);
        Assert.False(store.Has);
        Assert.Null(store.Read());
        Assert.Null(store.Problem);

        Assert.True(store.Write(Typed));
        Assert.True(store.Has);
        Assert.Equal(Typed, new PasswordStore(FilePath).Read());

        byte[] file = File.ReadAllBytes(FilePath);
        Assert.False(Holds(file, Encoding.UTF8.GetBytes("correct horse")));
        Assert.False(Holds(file, Encoding.Unicode.GetBytes("correct horse")));
        Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!)); // and nothing is left beside it
    }

    [Fact]
    public void A_new_password_takes_the_old_ones_place_and_forgetting_removes_the_file()
    {
        var store = new PasswordStore(FilePath);
        store.Write("first");
        store.Write("second");
        Assert.Equal("second", store.Read());
        store.Forget();
        Assert.False(store.Has);
        Assert.False(File.Exists(FilePath));
        Assert.Null(store.Read());
        store.Forget(); // nothing there: no complaint
        Assert.Null(store.Problem);
    }

    [Fact]
    public void A_file_that_this_user_did_not_make_for_this_is_not_a_password_and_says_so()
    {
        var store = new PasswordStore(FilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

        File.WriteAllBytes(FilePath, Encoding.UTF8.GetBytes("typed in by hand"));
        Assert.Null(store.Read());
        Assert.Equal("The kept password cannot be read by this user on this PC. Type it again.", store.Problem);

        // Encrypted by this user, and for something else.
        File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes("another program's"), Encoding.UTF8.GetBytes("another purpose"), DataProtectionScope.CurrentUser));
        Assert.Null(store.Read());
        Assert.NotNull(store.Problem);

        Assert.True(store.Write("typed again"));
        Assert.Null(store.Problem);
        Assert.Equal("typed again", store.Read());
    }
}
