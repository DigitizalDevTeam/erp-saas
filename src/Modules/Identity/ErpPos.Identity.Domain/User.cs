using ErpPos.SharedKernel;

namespace ErpPos.Identity.Domain;

/// <summary>
/// A person who logs in by tapping their tile and entering a PIN (LOGIN-POS-SECURITY §3.1).
/// The PIN is stored only as a salted hash (erp-saas stored it as plain text — spec S1).
/// </summary>
public sealed class User : Entity
{
    public const int MaxFailedAttempts = 5;

    private User()
    {
    }

    public User(string displayName, string pinHash)
    {
        Rename(displayName);
        SetPinHash(pinHash, mustChange: false, DateTime.UtcNow);
        IsActive = true;
        ShowOnLogin = true;
    }

    public string DisplayName { get; private set; } = string.Empty;

    /// <summary>Shown on the tile when there is no photo, e.g. "JS".</summary>
    public string Initials { get; private set; } = string.Empty;

    [NotAudited]
    public string PinHash { get; private set; } = string.Empty;

    public DateTime PinChangedAtUtc { get; private set; }

    /// <summary>Set after an admin gives a temporary PIN; the user must choose a new one at next login.</summary>
    public bool MustChangePin { get; private set; }

    public bool ShowOnLogin { get; set; }

    /// <summary>Login e-mail from ERP SaaS (sign in with e-mail and password, offline too).</summary>
    public string? Email { get; set; }

    /// <summary>ERP SaaS password hash (bcrypt), checked here so the password works without internet.</summary>
    [NotAudited]
    public string? PasswordHash { get; set; }

    public bool IsActive { get; set; }

    /// <summary>UI language of this user ("en" / "pt").</summary>
    public string Language { get; set; } = "en";

    [NotAudited]
    public int FailedAttempts { get; private set; }

    [NotAudited]
    public DateTime? LockedUntilUtc { get; private set; }

    [NotAudited]
    public DateTime? LastLoginAtUtc { get; private set; }

    public bool IsLocked(DateTime nowUtc) => LockedUntilUtc is { } until && until > nowUtc;

    public void Rename(string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        DisplayName = displayName.Trim();
        Initials = MakeInitials(DisplayName);
    }

    public void SetPinHash(string pinHash, bool mustChange, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pinHash);
        PinHash = pinHash;
        PinChangedAtUtc = nowUtc;
        MustChangePin = mustChange;
        FailedAttempts = 0;
        LockedUntilUtc = null;
    }

    /// <summary>
    /// Wrong PIN: after <see cref="MaxFailedAttempts"/> tries the tile locks for 1 minute,
    /// then 5, then 15 minutes for further repeats.
    /// </summary>
    public void RegisterFailedAttempt(DateTime nowUtc)
    {
        FailedAttempts++;
        if (FailedAttempts >= MaxFailedAttempts)
        {
            var rounds = FailedAttempts / MaxFailedAttempts;
            var minutes = rounds switch { 1 => 1, 2 => 5, _ => 15 };
            LockedUntilUtc = nowUtc.AddMinutes(minutes);
        }
    }

    public void RegisterSuccessfulLogin(DateTime nowUtc)
    {
        FailedAttempts = 0;
        LockedUntilUtc = null;
        LastLoginAtUtc = nowUtc;
    }

    public void Unlock()
    {
        FailedAttempts = 0;
        LockedUntilUtc = null;
    }

    private static string MakeInitials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var initials = parts.Length switch
        {
            0 => "?",
            1 => parts[0][..Math.Min(2, parts[0].Length)],
            _ => string.Concat(parts[0][0], parts[^1][0]),
        };
        return initials.ToUpperInvariant();
    }
}
