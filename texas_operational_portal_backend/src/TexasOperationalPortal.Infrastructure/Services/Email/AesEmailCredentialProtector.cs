using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TexasOperationalPortal.Application.Common.Interfaces.Email;

namespace TexasOperationalPortal.Infrastructure.Services.Email;

public sealed class AesEmailCredentialProtector : IEmailCredentialProtector
{
    private readonly byte[] _key;

    public AesEmailCredentialProtector(IConfiguration configuration)
    {
        var rawSecret = configuration["EmailIntegration:EncryptionKey"]
            ?? configuration["Jwt:Key"]
            ?? "TexasPortalDefaultEmailEncryptionFallbackKey2026!";

        _key = SHA256.HashData(Encoding.UTF8.GetBytes(rawSecret));
    }

    public string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;

        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var combined = new byte[12 + 16 + cipherBytes.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, 12);
        Buffer.BlockCopy(tag, 0, combined, 12, 16);
        Buffer.BlockCopy(cipherBytes, 0, combined, 28, cipherBytes.Length);

        return Convert.ToBase64String(combined);
    }

    public string Unprotect(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return string.Empty;

        var combined = Convert.FromBase64String(cipherText);
        if (combined.Length < 28)
            throw new CryptographicException("Invalid encrypted credential payload.");

        var nonce = new byte[12];
        var tag = new byte[16];
        var cipherBytes = new byte[combined.Length - 28];

        Buffer.BlockCopy(combined, 0, nonce, 0, 12);
        Buffer.BlockCopy(combined, 12, tag, 0, 16);
        Buffer.BlockCopy(combined, 28, cipherBytes, 0, cipherBytes.Length);

        var plainBytes = new byte[cipherBytes.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, cipherBytes, tag, plainBytes);

        return Encoding.UTF8.GetString(plainBytes);
    }
}
