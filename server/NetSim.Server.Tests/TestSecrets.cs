using System.Security.Cryptography;   // Rfc2898DeriveBytes, RandomNumberGenerator - to build an old-format hash by hand

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Secrets and hashes for the tests only - never the real ones (those live in user-secrets on the server computer).
// "static class" = no objects, just TestSecrets.Pepper, TestSecrets.LegacyHash(...)
internal static class TestSecrets
{
    // A token key for the tests (32+ characters, like the real one must be)
    public const string JwtKey = "test-only-key-that-is-long-enough-1234567890";

    // A pepper for the tests (step 16.10; 32+ characters, like the real one must be)
    public const string Pepper = "test-only-pepper-that-is-long-enough-12345";

    // Purpose:       Builds a password hash in the OLD format - exactly what PasswordHasher made before step 16.10
    //                ("iterations.salt.hash", no pepper). The test users are stored this way on purpose, so the tests
    //                also go through the real-life case: an account from before the pepper, which must still sign in,
    //                and is upgraded to the new format on the way.
    // Precondition:  receives password - the plain text.
    // Postcondition: returns the old-format string.
    public static string LegacyHash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);                                                   // a random salt
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);   // PBKDF2, no pepper
        return $"100000.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";                    // 3 parts, no "v2"
    }
}
