using System.Security.Cryptography;

namespace D5Monitor.Core;

// The linkPath is user-editable and may have travelled with a portable build. A name and
// installation ID are not evidence of local consent. Protect the digest, not credentials.
internal static class ProfileApproval
{
    static readonly byte[] Purpose = "D5Monitor/ProfileApproval/v2"u8.ToArray();
    static byte[] Digest(string linkPath, Profile profile, ShareGrant? share) =>
        SHA256.HashData(JsonFile.Encode(new
        {
            location = linkPath.ToUpperInvariant(),
            profile,
            target = share?.Target ?? ""
        }));

    public static ProfileLink Create(string linkPath, Profile profile, ShareGrant? share)
    {
        if (share != null && (!profile.Shared || !Paths.Same(profile.Dir(Place.Exchange), share.Root) ||
            !share.Matches(profile.Dir(Place.Exchange)))) throw new InputException("Подтвердите новую папку обмена.");
        try
        {
            byte[] proof = ProtectedData.Protect(Digest(linkPath, profile, share), Purpose, DataProtectionScope.CurrentUser);
            return new(2, profile.ConfigFile, profile.Installation, Environment.MachineName,
                share?.Root ?? "", Convert.ToBase64String(proof));
        }
        catch (CryptographicException) { throw new InputException("Windows не удалось сохранить подтверждение настроек."); }
    }

    public static bool Verify(string linkPath, ProfileLink link, Profile p, out ShareGrant? grant)
    {
        grant = null;
        if (link.Format != 2 || link.Machine != Environment.MachineName || p.Machine != Environment.MachineName ||
            p.Installation != link.Installation || !Paths.Same(p.ConfigFile, link.File) ||
            link.Approval is not { Length: > 0 and <= 4096 }) return false;
        try
        {
            var share = p.Shared && Paths.IsNetwork(p.Dir(Place.Exchange))
                ? ShareGrant.ForConfirmation(p.Dir(Place.Exchange)) : null;
            if (!Paths.Same(link.ConfirmedShare, share?.Root ?? "")) return false;
            byte[] saved = ProtectedData.Unprotect(Convert.FromBase64String(link.Approval), Purpose,
                DataProtectionScope.CurrentUser);
            if (!CryptographicOperations.FixedTimeEquals(saved, Digest(linkPath, p, share))) return false;
            grant = share;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or InputException) { return false; }
    }
}
