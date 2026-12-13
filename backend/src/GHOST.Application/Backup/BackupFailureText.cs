namespace GHOST.Application.Backup;

/// <summary>
/// Turns a failed backup or restore into one stable line: a code the admin's screen can explain in Arabic, followed by
/// the server's own words for whoever reads the log. The codes exist because the venue's likely failures are permissions
/// and folders, not disk space, and "CREATE DATABASE permission denied in database 'master'" means nothing to the owner.
///
/// The code is matched at the start of the message and is never truncated away, because a screen keyed on it must still
/// recognise the failure after the text was cut to fit the record.
/// </summary>
public static class BackupFailureText
{
    /// <summary>The database login is missing a permission the backup or the restore needs.</summary>
    public const string Permission = "BACKUP_PERMISSION:";

    /// <summary>SQL Server cannot write to (or read from) the backup folder.</summary>
    public const string Folder = "BACKUP_FOLDER:";

    /// <summary>The file is not a usable backup: corrupt, incomplete, or not a backup at all.</summary>
    public const string File = "BACKUP_FILE:";

    /// <summary>The disk cannot hold the file: the venue's disk is small and a rehearsal holds a second copy of the database.</summary>
    public const string Space = "BACKUP_SPACE:";

    /// <summary>The restore rehearsal could not run safely, or left a scratch database behind.</summary>
    public const string Restore = "RESTORE_TARGET:";

    private const int MaxDetailLength = 400;

    /// <summary>One line, never empty, always starting with a code the screen knows or with the server's own message.</summary>
    public static string Describe(Exception exception)
    {
        var text = Messages(exception);
        var detail = First(exception);

        if (Contains(text, "BACKUP DATABASE permission denied"))
            return Permission + "BACKUP DATABASE — " + detail;

        if (Contains(text, "BACKUP LOG permission denied"))
            return Permission + "BACKUP LOG — " + detail;

        if (Contains(text, "CREATE DATABASE permission denied"))
            return Permission + "CREATE DATABASE — " + detail;

        if (Contains(text, "RESTORE DATABASE permission denied") || Contains(text, "RESTORE permission denied"))
            return Permission + "RESTORE DATABASE — " + detail;

        // Out of space is its own answer: on a small venue disk a backup, and above all a restored copy, needs room, and
        // "fix the folder permission" would send the admin to the wrong place.
        if (Contains(text, "insufficient free space") || Contains(text, "not enough space")
            || Contains(text, "The disk is full") || Contains(text, "not enough disk space")
            || Contains(text, "free up space") || Contains(text, "error 112"))
            return Space + "The disk cannot hold it — " + detail;

        // A file that is gone is not a folder problem: telling the admin to fix folder permissions would send him to the
        // wrong place, so the missing file is named before the folder is blamed.
        if (Contains(text, "Operating system error 2") || Contains(text, "The system cannot find the file")
            || Contains(text, "Could not find file"))
            return File + " The backup file is no longer on disk — " + detail;

        // The login can start a backup but not write where it was told to: a folder or service-account problem, which the
        // admin fixes in Windows, not in GHOST.
        if (Contains(text, "Cannot open backup device") || Contains(text, "Operating system error 5")
            || Contains(text, "Access is denied") || Contains(text, "The system cannot find the path"))
            return Folder + "SQL Server cannot write the backup folder — " + detail;

        if (Contains(text, "is incorrectly formed") || Contains(text, "is not a valid backup")
            || Contains(text, "the backup set") || Contains(text, "Media family"))
            return File + " — " + detail;

        return detail;
    }

    private static string First(Exception exception)
    {
        var message = exception.Message;
        if (string.IsNullOrWhiteSpace(message))
            message = exception.GetType().Name;
        message = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return message.Length > MaxDetailLength ? message[..MaxDetailLength] : message;
    }

    private static string Messages(Exception exception)
    {
        var parts = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
            parts.Add(current.Message);
        return string.Join(" | ", parts);
    }

    private static bool Contains(string text, string fragment)
        => text.Contains(fragment, StringComparison.OrdinalIgnoreCase);
}
