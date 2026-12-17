using LaunchFlow.Models;

namespace LaunchFlow.Services;

/// <summary>
/// Decides when Auto login may use classified field discovery versus explicit
/// custom selectors. Username and password decisions are independent: customizing
/// the username selector must not disable authentication-purpose classification
/// while the password selector remains the built-in default. A remembered
/// <see cref="LoginRecipe.CustomSelectors"/> value is only a preference label —
/// never permission to skip classification for any default selector.
/// </summary>
public static class LoginFieldDiscovery
{
    public const string StandardUsernameSelector = LoginFieldDefaults.UsernameSelector;
    public const string StandardPasswordSelector = LoginFieldDefaults.PasswordSelector;

    /// <summary>Pre-identity expansion default still stored on many website rows.</summary>
    public const string LegacyUsernameSelector =
        "input[type='email'], input[name*='user' i], input[name*='email' i], #username, #email";

    /// <summary>2026 built-in default retained for existing encrypted workflows.</summary>
    public const string PreviousUsernameSelector =
        "input[type='email'], input[name*='user' i], input[name*='email' i], input[name*='identity' i], " +
        "#username, #email, #identity, input[name='identity' i]";

    /// <summary>Pre-secret expansion default still stored on many website rows.</summary>
    public const string LegacyPasswordSelector =
        "input[type='password'], #password";

    /// <summary>
    /// True when both selectors still use built-in defaults (legacy combined gate).
    /// Prefer the username/password-specific helpers for fill decisions.
    /// </summary>
    public static bool UsesAutomaticDiscovery(WebsiteWorkflow workflow) =>
        UsesAutomaticUsernameDiscovery(workflow) && UsesAutomaticPasswordDiscovery(workflow);

    public static bool UsesAutomaticUsernameDiscovery(WebsiteWorkflow workflow) =>
        UsesAutomaticUsernameDiscovery(workflow.UsernameSelector);

    public static bool UsesAutomaticUsernameDiscovery(string? usernameSelector) =>
        string.Equals(usernameSelector, StandardUsernameSelector, StringComparison.Ordinal) ||
        string.Equals(usernameSelector, PreviousUsernameSelector, StringComparison.Ordinal) ||
        string.Equals(usernameSelector, LegacyUsernameSelector, StringComparison.Ordinal);

    public static bool UsesAutomaticPasswordDiscovery(WebsiteWorkflow workflow) =>
        UsesAutomaticPasswordDiscovery(workflow.PasswordSelector);

    public static bool UsesAutomaticPasswordDiscovery(string? passwordSelector) =>
        string.Equals(passwordSelector, StandardPasswordSelector, StringComparison.Ordinal) ||
        string.Equals(passwordSelector, LegacyPasswordSelector, StringComparison.Ordinal);
}
