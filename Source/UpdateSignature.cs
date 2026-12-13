using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Faemyr;

// Release signature for the Windows updater. The release builder signs
// SHA256SUMS.txt with a private ECDSA P-256 key that never leaves the
// release machine; the app trusts only the public keys listed here. A release
// whose checksum list is unsigned, signed by an unknown key or signed for a
// different tag is never installed in place: the update falls back to the
// release page. SHA-256 sums then tie every download to the signed list.
//
// The signature file (SHA256SUMS.txt.sig) is four ASCII lines:
//   faemyr-update-signature-v1
//   key <first 16 hex digits of SHA-256(SubjectPublicKeyInfo)>
//   tag <release tag, e.g. v1.0.4>
//   sig <base64 IEEE P1363 r||s, 64 bytes>
// This file is also compiled into Installer/UpdateSigning, the release signer.
public static class UpdateSignature
{
    public const string FileName = "SHA256SUMS.txt.sig";
    const string Header = "faemyr-update-signature-v1";
    const int MaxFileBytes = 1024;

    // SubjectPublicKeyInfo (DER, base64) of each trusted release key. To rotate,
    // ship a release that trusts both keys, then sign later releases with the new one.
    static readonly string[] Published =
    [
     // 9ea78672a581fb72, created 2026-12-11 for Faemyr 1.0.3.
     "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEoyozbwYiK/t3TToks6eUTYXKTU5edb0K00McyeUHVgl9Bat32SLzwUOfMzQMnmat91nh3gLGEDf4MOjq6N+CrA=="
    ];

    // Tests sign with their own throwaway key.
    internal static IReadOnlyList<string>? TrustedKeysOverride { get; set; }
    static IEnumerable<string> Trusted => TrustedKeysOverride ?? Published;

    // The release packager asks the packaged build itself whether its updater would
    // accept a signed checksum list, so the decision rests on the keys and code
    // that ship, not on the packager's own copy of the source.
    public const string VerifyArgument = "--verify-update-signature";

    // 0 when this build would install the release in place, 1 when it would not.
    public static int VerifyFiles(string sumsPath, string signaturePath, string tag)
    {
        try
        {
            Verify(tag, File.ReadAllBytes(sumsPath), File.ReadAllBytes(signaturePath));
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or FormatException or CryptographicException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    public static string KeyId(byte[] publicKey) => Convert.ToHexString(SHA256.HashData(publicKey))[..16].ToLowerInvariant();

    // The exact bytes that are signed and verified for a release's checksum list.
    // The purpose line keeps this key's signatures from being reused for anything
    // else; the tag binds the list to one release, so an older signed list cannot
    // be relabelled as a newer release. A tag never contains a line break, so the
    // boundary before the unchanged list bytes is unambiguous.
    internal static byte[] Message(string tag, byte[] sums)
    {
        if (tag.Length == 0 || tag.IndexOfAny(['\r', '\n']) >= 0)
            throw new InvalidDataException("The release tag cannot be signed.");
        return [.. Encoding.UTF8.GetBytes(Header + "\n" + tag + "\n"), .. sums];
    }

    public static string Sign(string tag, byte[] sums, ECDsa key)
    {
        if (key.KeySize != 256)
            throw new CryptographicException("The release key must be ECDSA P-256.");
        byte[] signature = key.SignData(Message(tag, sums), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{Header}\nkey {KeyId(key.ExportSubjectPublicKeyInfo())}\ntag {tag}\nsig {Convert.ToBase64String(signature)}\n";
    }

    // Throws InvalidDataException unless a trusted key signed these sums for this tag.
    public static void Verify(string tag, byte[] sums, byte[] signatureFile)
    {
        if (signatureFile.Length > MaxFileBytes)
            throw new InvalidDataException("The update signature is too large.");
        string text;
        try
        { text = new UTF8Encoding(false, true).GetString(signatureFile); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("The update signature is not text.", ex); }
        string[] lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        if (lines.Length != 4 || lines[0] != Header || !lines[1].StartsWith("key ", StringComparison.Ordinal) ||
           !lines[2].StartsWith("tag ", StringComparison.Ordinal) || !lines[3].StartsWith("sig ", StringComparison.Ordinal))
            throw new InvalidDataException("The update signature is malformed.");
        if (lines[2][4..] != tag)
            throw new InvalidDataException("The update signature belongs to a different release.");
        byte[] signature;
        try
        { signature = Convert.FromBase64String(lines[3][4..]); }
        catch (FormatException ex) { throw new InvalidDataException("The update signature is malformed.", ex); }
        if (signature.Length != 64)
            throw new InvalidDataException("The update signature is malformed.");
        string keyId = lines[1][4..];
        foreach (string encoded in Trusted)
        {
            byte[] publicKey = Convert.FromBase64String(encoded);
            if (KeyId(publicKey) != keyId)
                continue;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            if (key.KeySize == 256 && key.VerifyData(Message(tag, sums), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return;
            throw new InvalidDataException("The update signature is not valid.");
        }
        throw new InvalidDataException("The update is signed by an unknown key.");
    }
}
