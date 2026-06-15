using System.Text;
using System.Security.Cryptography;

namespace Shared.Security
{
    public static class AesPayloadProtector
    {
        public static (string EncryptedPayload, string Iv) Encrypt(
            string plainText,
            byte[] key)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            aes.GenerateIV();

            using var encryptor = aes.CreateEncryptor();

            var plainBytes = Encoding.UTF8.GetBytes(plainText);
            var encryptedBytes = encryptor.TransformFinalBlock(
                plainBytes,
                0,
                plainBytes.Length);

            return (
                Convert.ToBase64String(encryptedBytes),
                Convert.ToBase64String(aes.IV));
        }

        public static string Decrypt(
            string encryptedPayload,
            string iv,
            byte[] key)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = Convert.FromBase64String(iv);

            using var decryptor = aes.CreateDecryptor();

            var encryptedBytes = Convert.FromBase64String(encryptedPayload);
            var plainBytes = decryptor.TransformFinalBlock(
                encryptedBytes,
                0,
                encryptedBytes.Length);

            return Encoding.UTF8.GetString(plainBytes);
        }
    }
}
