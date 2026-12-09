using System.Security.Cryptography;  // RandomNumberGenerator, Rfc2898DeriveBytes (PBKDF2), HMACSHA256, CryptographicOperations
using System.Text;                   // Encoding - text -> bytes

namespace NetSim.Server.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Turns passwords (and the emailed 6-digit codes) into hashes, and checks a typed password against a stored hash.
// Three layers protect a stored password:
//   1) PBKDF2 - the hash is computed 100,000 times on purpose, so every guess costs an attacker time;
//   2) a SALT - 16 random bytes, different for every password, stored next to the hash: ready-made tables of hashes of
//      common passwords are useless, and two users with the same password get different hashes;
//   3) a PEPPER (step 16.10) - one secret for the whole server, kept in user-secrets and NEVER in the database: someone
//      who steals only the database can't even start guessing, because a part of every hash is missing.
// Two stored formats (step 16.10):
//   "v2.iterations.salt.hash" - the current one, WITH the pepper;
//   "iterations.salt.hash"    - the old one (before step 16.10), without it. It is still accepted, and a user's password
//                               is re-hashed into v2 at their next successful sign-in (see NeedsUpgrade, AuthService).
// static class: no state is kept between calls - every method is input -> output
public static class PasswordHasher
{
    // The mark at the start of a current-format hash
    private const string CurrentVersion = "v2";

    // 16 bytes = 128 bits - a standard salt size (the chance of two identical salts is negligible)
    private const int SaltSize = 16;
    // 32 bytes = 256 bits - the natural output size of SHA-256
    private const int HashSize = 32;
    // 100,000 rounds: how "expensive" (deliberately slow) one hash is - the main defence against guessing
    private const int Iterations = 100_000;
    // static readonly (not const), because HashAlgorithmName is a struct, not a primitive type
    private static readonly HashAlgorithmName Algorithm = HashAlgorithmName.SHA256;

    // Purpose:       Hashes a password (or a code) with a new random salt and the pepper, in the current format.
    // Precondition:  receives password - the plain text; pepper - the server's secret pepper (Security:Pepper).
    // Postcondition: returns one "v2.iterations.salt.hash" string to store in the database. The same password gives a
    //                different string every time (a new salt).
    public static string Hash(string password, string pepper)
    {
        // A fresh random salt - from a CRYPTOGRAPHIC random generator (its output can't be predicted)
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);

        // PBKDF2 over the peppered password
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(AddPepper(password, pepper), salt, Iterations, Algorithm, HashSize);

        // The four parts, with dots between them. Base64 = bytes written as plain text
        return $"{CurrentVersion}.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    // Purpose:       Checks a typed password (or code) against a stored hash, in either format.
    // Precondition:  receives password - what was typed; stored - the string from the database (may be empty or
    //                broken); pepper - the server's secret pepper.
    // Postcondition: returns true only when the password matches. A broken or empty stored string gives false, never
    //                an exception. The comparison takes the same time whether the first byte or the last one differs.
    public static bool Verify(string password, string stored, string pepper)
    {
        // An empty hash (e.g. an account made with Google only, which has no password) - nothing can match
        if (string.IsNullOrEmpty(stored))
            return false;

        // Split into its parts: 4 for the current format, 3 for the old one
        string[] parts = stored.Split('.');

        // Which format? The current one starts with "v2" and has 4 parts; the old one has 3 parts and no pepper
        bool current = parts.Length == 4 && parts[0] == CurrentVersion;
        bool old = parts.Length == 3;
        if (!current && !old)
            return false;   // not a hash we know

        // "offset" = where the iterations part starts: after "v2" (1) in the current format, at the start (0) in the old
        int offset = current ? 1 : 0;

        // "try" = a part that is not valid Base64 (a broken string in the database) throws FormatException
        try
        {
            // The number of rounds, the salt and the stored hash. TryParse = no exception for a broken number
            if (!int.TryParse(parts[offset], out int iterations) || iterations < 1)
                return false;
            byte[] salt = Convert.FromBase64String(parts[offset + 1]);
            byte[] expected = Convert.FromBase64String(parts[offset + 2]);

            // The same computation as when it was stored: WITH the pepper in the current format, without it in the old one
            string input = current ? AddPepper(password, pepper) : password;
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(input, salt, iterations, Algorithm, expected.Length);

            // Compare in constant time: an ordinary comparison stops at the first different byte, so an attacker who
            // measures answer times could learn how much of a guess was right ("timing attack")
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;   // a broken stored string
        }
    }

    // Purpose:       Says whether a stored hash is in the old format (without the pepper) and should be re-hashed.
    // Precondition:  receives stored - the string from the database.
    // Postcondition: returns true for an old-format hash; false for a current one (or an empty one - nothing to upgrade).
    public static bool NeedsUpgrade(string stored) =>
        !string.IsNullOrEmpty(stored) && !stored.StartsWith(CurrentVersion + ".");

    // Purpose:       Mixes the pepper into a password, before PBKDF2.
    // Precondition:  receives password; pepper.
    // Postcondition: returns HMAC-SHA256(key: pepper, data: password) as Base64 text - a value that can only be computed
    //                by someone who knows the pepper. HMAC (and not just password + pepper glued together) is the standard
    //                way to combine a secret key with data.
    private static string AddPepper(string password, string pepper) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(pepper), Encoding.UTF8.GetBytes(password)));
}
