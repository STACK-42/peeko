using Peeko.Core;

// Signs a Windows update zip the way scripts/sign-update.swift signs the Mac's DMG: an Ed25519
// signature over the file's bytes, base64, from the same SPARKLE_PRIVATE_KEY (a base64 32-byte seed).
// Usage: SPARKLE_PRIVATE_KEY=<seed> dotnet run --project windows/tools/Peeko.SignUpdate -- <file>
// Prints the signature. Refuses a key whose public half isn't the one the app trusts.
if (args.Length != 1)
{
    Console.Error.WriteLine("usage: Peeko.SignUpdate <file>");
    return 2;
}

byte[] seed;
try
{
    seed = Convert.FromBase64String((Environment.GetEnvironmentVariable("SPARKLE_PRIVATE_KEY") ?? "").Trim());
}
catch (FormatException)
{
    seed = Array.Empty<byte>();
}
if (seed.Length != 32)
{
    Console.Error.WriteLine("SPARKLE_PRIVATE_KEY is missing or not a base64 Ed25519 seed");
    return 1;
}
if (UpdateSignature.PublicKeyFor(seed) != UpdateSignature.PublicKey)
{
    Console.Error.WriteLine("SPARKLE_PRIVATE_KEY doesn't match the public key Peeko trusts (UpdateSignature.PublicKey)");
    return 1;
}

var data = File.ReadAllBytes(args[0]);
var signature = UpdateSignature.Sign(data, seed);
if (!UpdateSignature.IsValid(data, signature)) return 1;
Console.WriteLine(signature);
return 0;
