using System.Security.Cryptography;
using Faemyr;

// new-key <private-key.pem>          Creates the release key (refuses to overwrite).
// sign <SHA256SUMS.txt> <tag> <private-key.pem> <output.sig>
//                                    Writes the signature to <output.sig>. The release
//                                    packager publishes it only after the packaged
//                                    Faemyr.exe has verified it (--verify-update-signature).
try
{
    switch (args)
    {
        case ["new-key", var path]:
            {
                if (File.Exists(path))
                    throw new IOException("A key already exists at " + path + "; it was not replaced.");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file))
                    writer.Write(key.ExportPkcs8PrivateKeyPem());
                byte[] publicKey = key.ExportSubjectPublicKeyInfo();
                Console.WriteLine("Private key: " + Path.GetFullPath(path));
                Console.WriteLine("Key id: " + UpdateSignature.KeyId(publicKey));
                Console.WriteLine("Public key (add to UpdateSignature.Published): " + Convert.ToBase64String(publicKey));
                return 0;
            }
        case ["sign", var sumsPath, var tag, var keyPath, var output]:
            {
                byte[] sums = File.ReadAllBytes(sumsPath);
                using var key = ECDsa.Create();
                key.ImportFromPem(File.ReadAllText(keyPath));
                // Only signs: which keys installed copies accept is decided by the
                // packaged build, which the packager asks before publishing this.
                string signature = UpdateSignature.Sign(tag, sums, key);
                using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file, new System.Text.UTF8Encoding(false)))
                    writer.Write(signature);
                Console.WriteLine("Signed " + tag + " with key " + UpdateSignature.KeyId(key.ExportSubjectPublicKeyInfo()) + ": " + output);
                return 0;
            }
        default:
            Console.Error.WriteLine("Usage: new-key <private-key.pem> | sign <SHA256SUMS.txt> <tag> <private-key.pem> <output.sig>");
            return 2;
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or ArgumentException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
