using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DesktopIconGrid.ElevatedDrives;

/// <summary>
/// Who may change the helper's files (0.20.0 plan 53 WP5): administrators, the system and Windows' own installer, nobody else.
/// What the task starts must not be something the user's programs can replace.
/// </summary>
internal static class Protection
{
    private const FileSystemRights Writing =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes
        | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership
        | (FileSystemRights)0x50000000; // GENERIC_WRITE and GENERIC_ALL, as some entries have them

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);
    private static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    /// <summary>A folder or file that is there, is no link, is owned by one of the three and gives nobody else any right to change it.</summary>
    public static bool OnlyAdministratorsWrite(FileSystemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Refresh();
        if (!item.Exists || item.LinkTarget is not null)
        {
            return false;
        }

        FileSystemSecurity security = item is DirectoryInfo folder ? folder.GetAccessControl() : ((FileInfo)item).GetAccessControl();
        return security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && MayWrite(owner)
            && security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .All(rule => rule.AccessControlType == AccessControlType.Deny || (rule.FileSystemRights & Writing) == 0 || MayWrite((SecurityIdentifier)rule.IdentityReference)
                    || (rule.IdentityReference.Equals(CreatorOwner) && rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly))); // what is made in it is made by administrators
    }

    /// <summary>The option's own folder: its rights said outright, not taken from what is above it.</summary>
    public static DirectorySecurity ForFolder()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(Administrators);
        foreach (var (who, rights) in new[] { (Administrators, FileSystemRights.FullControl), (System, FileSystemRights.FullControl), (Users, FileSystemRights.ReadAndExecute) })
        {
            security.AddAccessRule(new FileSystemAccessRule(who, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }

    /// <summary>The copied program: read and started by everyone, as programs there are.</summary>
    public static FileSecurity ForProgram()
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(Administrators);
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        return security;
    }

    /// <summary>A user's state or log: read by that user, not by the PC's others, since it names their paths.</summary>
    public static FileSecurity ForUserFile(SecurityIdentifier user)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(Administrators);
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Read, AccessControlType.Allow));
        return security;
    }

    private static bool MayWrite(SecurityIdentifier who) => who.Equals(Administrators) || who.Equals(System) || who.Equals(TrustedInstaller);
}
