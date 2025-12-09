using System.Security.Cryptography;
using System.Text;

namespace Services;

public class PasswordHasher
{
    private const int Iterations = 100_000;
    private const int KeySize = 32;

    public (string Hash, string Salt) Hash(string password)
    {
        var saltBytes = RandomNumberGenerator.GetBytes(16);
        var hashBytes = Rfc2898DeriveBytes.Pbkdf2(
            password,
            saltBytes,
            Iterations,
            HashAlgorithmName.SHA256,
            KeySize);

        return (Convert.ToHexString(hashBytes), Convert.ToHexString(saltBytes));
    }

    public bool Verify(string password, string storedHashHex, string storedSaltHex)
    {
        var saltBytes = Convert.FromHexString(storedSaltHex);
        var hashBytes = Rfc2898DeriveBytes.Pbkdf2(
            password,
            saltBytes,
            Iterations,
            HashAlgorithmName.SHA256,
            KeySize);

        var computedHex = Convert.ToHexString(hashBytes);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(computedHex),
            Encoding.ASCII.GetBytes(storedHashHex));
    }
}
