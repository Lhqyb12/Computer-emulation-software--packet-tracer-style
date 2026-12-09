using System.Text;   // Encoding - counts the bytes of a text

namespace NetSim.Server.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.8: checks the server's secrets ONCE, when it starts - so a missing or weak secret stops the server at once with
// one clear line, instead of letting it run and fail (or run unsafely) later.
// The secrets live in "user-secrets" on the server computer, never in the code or in git.
// "static class" = no objects - just call StartupChecks.FindProblem(...)
public static class StartupChecks
{
    // The shortest secret key accepted, in bytes. The tokens are signed with HMAC-SHA256, whose key should be at least
    // as long as its result - 256 bits = 32 bytes. A shorter key is easier to guess, and a guessed key lets anyone
    // make tokens that the server would accept as real
    public const int MinSecretBytes = 32;

    // Purpose:       Looks for a problem in the secrets the server needs.
    // Precondition:  receives config - the server's settings (appsettings.json + user-secrets).
    // Postcondition: returns null when everything is in order; otherwise one line that says what is wrong and how to
    //                fix it. Never returns a secret's value - only its name and length.
    public static string? FindProblem(IConfiguration config)
    {
        // The key that signs every token
        string? jwtKey = config["Jwt:Key"];

        // Missing altogether
        if (string.IsNullOrWhiteSpace(jwtKey))
            return "The secret Jwt:Key is missing. Set it with dotnet user-secrets (at least 32 random characters).";

        // Too short. "GetByteCount" = how many bytes the text takes (a Hebrew letter takes 2, an English one 1)
        int bytes = Encoding.UTF8.GetByteCount(jwtKey);
        if (bytes < MinSecretBytes)
            return $"The secret Jwt:Key is too short ({bytes} bytes). It must be at least {MinSecretBytes} bytes.";

        // Step 16.10: the pepper mixed into every password before hashing. Without it nobody could sign in, and a short
        // one would be easy to guess - so the same two checks
        string? pepper = config["Security:Pepper"];
        if (string.IsNullOrWhiteSpace(pepper))
            return "The secret Security:Pepper is missing. Set it with dotnet user-secrets (at least 32 random characters).";
        int pepperBytes = Encoding.UTF8.GetByteCount(pepper);
        if (pepperBytes < MinSecretBytes)
            return $"The secret Security:Pepper is too short ({pepperBytes} bytes). It must be at least {MinSecretBytes} bytes.";

        // All good
        return null;
    }
}
