namespace LaunchFlow.Models;

/// <summary>
/// Built-in Auto login selectors. Remains the product default for new workflows
/// and the signal that automatic form classification is still allowed.
/// </summary>
public static class LoginFieldDefaults
{
    // Candidate coverage follows modern browser password-manager identifier
    // hints. The AUTOFILL CLASSIFIER still requires a real login form/stage
    // and resolves ambiguity before anything is filled. These selectors alone
    // are never permission to write a credential.
    public const string UsernameSelector =
        "input[autocomplete~='username' i], input[type='email'], " +
        "input[name*='user' i], input[name*='email' i], input[name*='identity' i], " +
        "input[name*='login' i], input[name*='identifier' i], " +
        "input[name*='account' i], input[name*='member' i], input[name*='employee' i], " +
        "input[id*='user' i], input[id*='email' i], input[id*='login' i], " +
        "input[id*='identity' i], input[id*='identifier' i], " +
        "input[id*='account' i], input[id*='member' i], input[id*='employee' i], " +
        "input[placeholder*='username' i], input[placeholder*='user id' i], " +
        "input[placeholder*='login' i], input[placeholder*='email' i], " +
        "input[placeholder*='account id' i], input[placeholder*='employee id' i], " +
        "input[aria-label*='username' i], input[aria-label*='user id' i], " +
        "input[aria-label*='login' i], input[aria-label*='email' i], " +
        "#username, #email, #identity";

    public const string PasswordSelector =
        "input[type='password'], #password, input[name='secret' i], #secret";

    // Includes common SPA login buttons (ThousandEyes uses type=button#submit-button).
    public const string SubmitSelector =
        "button[type='submit'], input[type='submit'], button#submit-button, button.submit-button";

    /// <summary>Pre-0.7.54 default still stored on many existing website rows.</summary>
    public const string LegacySubmitSelector =
        "button[type='submit'], input[type='submit']";

    public static bool IsBuiltInSubmitSelector(string? selector) =>
        string.Equals(selector, SubmitSelector, StringComparison.Ordinal) ||
        string.Equals(selector, LegacySubmitSelector, StringComparison.Ordinal);
}
