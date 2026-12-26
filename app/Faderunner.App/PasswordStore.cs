using System.Security.Cryptography;
using System.Text;

namespace Faderunner.App;

/// <summary>
/// The broker's password, in a file of its own under %LOCALAPPDATA%\Faderunner. Windows
/// encrypts it for the signed-in user (the data protection API, through ProtectedData with
/// DataProtectionScope.CurrentUser): only that user can read it back, and as a rule only on
/// this PC. It is never in config.json, in the log or in git, and the app never shows it.
/// </summary>
internal sealed class PasswordStore(string path)
{
    /// <summary>
    /// Goes into the encryption with the password, so that what comes out is this app's and
    /// for this purpose. It is not a secret.
    /// </summary>
    private readonly byte[] entropy = Encoding.UTF8.GetBytes("Faderunner: the MQTT broker's password");

    public string FilePath { get; } = path;

    /// <summary>A password is kept. Whether it can be read back is <see cref="Read"/>'s to say.</summary>
    public bool Has => File.Exists(FilePath);

    /// <summary>Why the kept password could not be read or written, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The password, or null if none is kept or it cannot be read.</summary>
    public string? Read()
    {
        byte[]? plain = null;
        try
        {
            if (!File.Exists(FilePath))
            {
                Problem = null;
                return null;
            }
            plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), entropy, DataProtectionScope.CurrentUser);
            Problem = null;
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            // Made by another user, on another PC, or not by this app at all.
            Problem = $"The kept password cannot be read by this user on this PC. Type it again.";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"The kept password could not be opened: " + ex.Message;
            return null;
        }
        finally
        {
            if (plain is not null)
            {
                Array.Clear(plain);
            }
        }
    }

    /// <summary>Keeps a password in place of the one there was. False, with <see cref="Problem"/>, if it could not be written.</summary>
    public bool Write(string password)
    {
        byte[] plain = Encoding.UTF8.GetBytes(password);
        try
        {
            byte[] kept = ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // Beside the file and moved over it, so that it is always the old one or the new one.
            string fresh = FilePath + ".new";
            File.WriteAllBytes(fresh, kept);
            File.Move(fresh, FilePath, overwrite: true);
            Problem = null;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Problem = $"The password could not be kept: " + ex.Message;
            return false;
        }
        finally
        {
            Array.Clear(plain);
        }
    }

    public void Forget()
    {
        try
        {
            File.Delete(FilePath);
            Problem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"The kept password could not be removed: " + ex.Message;
        }
    }
}
