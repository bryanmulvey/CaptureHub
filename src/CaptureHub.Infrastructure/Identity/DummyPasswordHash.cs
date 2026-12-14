using System.Security.Cryptography;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CaptureHub.Infrastructure.Identity;

/// <summary>
/// Burns the same password-hashing time for an unknown username as for a known one, so response time does not
/// reveal which usernames exist. The hash is made with the real hasher so it always uses the current settings.
/// </summary>
internal sealed class DummyPasswordHash
{
    private readonly PasswordHasher<OwnerUser> _hasher;
    private readonly OwnerUser _user = new();
    private readonly string _hash;

    // Own hasher instance built from the same options: the shared IPasswordHasher is scoped, this type is a singleton.
    public DummyPasswordHash(IOptions<PasswordHasherOptions> hasherOptions)
    {
        _hasher = new PasswordHasher<OwnerUser>(hasherOptions);
        _hash = _hasher.HashPassword(_user, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }

    public void Verify(string password) => _ = _hasher.VerifyHashedPassword(_user, _hash, password);
}
