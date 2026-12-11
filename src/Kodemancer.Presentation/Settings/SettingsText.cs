using System.Globalization;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// M3-15: every word of Settings as the approved frames draw them (<c>main/Settings.png</c>, <c>gap2/SettingsConnection.png</c>,
/// <c>gap2/SettingsStates.png</c>, the Settings column of <c>gap2/StatesA.png</c>), in the owner's plain vocabulary (AI service,
/// spending limit, the AI; BLUEPRINT principle 10). Codes are not here: they are shown as they are behind "Show details".
/// Words the frames do not draw (the Advanced pages' headers, Appearance, the price lines) follow the same voice.
/// </summary>
public static class SettingsText
{
    public const string Title = "Settings";
    public const string SavesByThemselves = "changes save by themselves";
    public const string SavesByThemselvesAlone = "Changes save by themselves";

    /// <summary>"Project invoicer · changes save by themselves".</summary>
    public static string Subtitle(string? project) => project is null ? SavesByThemselvesAlone : "Project " + project + " · " + SavesByThemselves;

    // AI services (main/Settings).
    public const string Services = "AI services";
    public const string ServicesIntro = "Kodemancer uses these to plan, build and check your work. You pay each service directly.";
    public const string Works = "Works";
    public const string NeedsAKey = "Needs a key";
    public const string KeySaved = "Key saved";
    public const string NoKey = "No key";
    public const string NoKeyNeeded = "No key needed";
    public const string DidNotWork = "Didn't work";
    public const string Testing = "Testing…";
    public const string NotUsedYet = "Not used yet";
    public const string MoreFor = "More for ";
    public const string Test = "Test";

    /// <summary>What Narrator hears when a service's state settles ("Claude: Works").</summary>
    public static string StatusNotice(string service, string status) => service + ": " + status;
    public const string ReplaceKey = "Replace key";
    public const string ShowDetails = "Show details";
    public const string HideDetails = "Hide details";
    public const string SaveKey = "Save key";
    public const string KeyKept = "Kept only in Windows. Kodemancer never shows it again and never writes it to files or logs.";
    public const string ApiKey = "API key";
    public const string AddService = "Add an AI service";

    /// <summary>"DeepSeek needs your key before it can be used." (the bold name is a Run).</summary>
    public const string NeedsYourKey = " needs your key before it can be used.";

    public const string ReplaceKeyLead = "A new key for ";
    public const string ReplaceKeyRest = " replaces the saved one.";

    // What a service is used for: "Claude · planning and reviews".
    public static string UsedFor(string? family, IReadOnlyList<string> uses) =>
        uses.Count == 0 ? (family is null ? NotUsedYet : family + " · " + NotUsedYet.ToLowerInvariant()) : Join(family, Words(uses));

    private static string Join(string? family, string uses) => family is null ? uses : family + " · " + uses;

    /// <summary>"planning", "planning and reviews", "planning, building and reviews".</summary>
    public static string Words(IReadOnlyList<string> parts) => parts.Count switch
    {
        0 => string.Empty,
        1 => parts[0],
        _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
    };

    public static string TierUse(Tier tier) => tier switch
    {
        Tier.Deep => "planning",
        Tier.Standard => "building",
        _ => "quick tasks",
    };

    public const string ReviewsUse = "reviews";

    /// <summary>The row's details: "Anthropic Messages · api.anthropic.com".</summary>
    public static string Details(ProtocolFamily protocol, string? address) =>
        ProtocolName(protocol) + (address is { Length: > 0 } a ? " · " + a : string.Empty);

    public static string ProtocolName(ProtocolFamily protocol) => protocol switch
    {
        ProtocolFamily.AnthropicMessages => "Anthropic Messages",
        ProtocolFamily.OpenAIResponses => "OpenAI Responses",
        ProtocolFamily.Gemini => "Gemini",
        _ => "Chat Completions",
    };

    // Empty and loading (gap2/StatesA, gap2/SettingsStates C).
    public const string NoServiceTitle = "No AI service yet";
    public const string NoServiceBody = "Planning and building need one. You can open projects and look around without it.";
    public const string CheckingKeys = "Checking your saved keys";
    public const string ConfigDamagedTitle = "Your AI services file is damaged";
    public const string ConfigDamagedBody = "Kodemancer could not read it, so nothing is saved over it. Fix the file or move it away, then open Settings again.";
    public const string OpenTheFile = "Open the file";

    // M3-36: a damaged file is set aside and started again; this line stays until the file is saved again.
    public const string ConfigResetTitle = "Your AI services file was damaged";
    public const string ConfigResetBody = "Kodemancer kept a copy of it in the same folder and started again with no AI service. Add your AI service again to plan and build.";

    public static string ConfigNoticeTitle(bool reset) => reset ? ConfigResetTitle : ConfigDamagedTitle;

    public static string ConfigNoticeBody(bool reset) => reset ? ConfigResetBody : ConfigDamagedBody;

    // Add an AI service (gap2/SettingsConnection).
    public const string Cancel = "Cancel";
    public const string WhichService = "1 · Which service?";
    public const string YourKey = "2 · Your key";
    public const string YourAddress = "2 · Its address";
    public const string KeySavedNeverShown = "Saved in Windows, never shown again";
    public const string Replace = "Replace";
    public const string NoKeyYet = "No key yet?";
    public const string Connect = "Connect";
    public const string Done = "Done";
    public const string AdvancedNameAddress = "Advanced · name, address and protocol";
    public const string Name = "Name";
    public const string Address = "Address";
    public const string Protocol = "Protocol";
    public const string ModelToTest = "Model to test with";
    public const string ModelToTestHint = "The name of one model, as your service lists it.";

    /// <summary>"Get one at openrouter.ai".</summary>
    public static string GetOneAt(string site) => "Get one at " + site;

    /// <summary>"Connected. OpenRouter works."</summary>
    public static string Connected(string service) => "Connected. " + service + " works.";

    /// <summary>"Kodemancer can now use its 318 models." / "Kodemancer can now use it."</summary>
    public static string CanUse(int models) => models switch
    {
        0 => "Kodemancer can now use it.",
        1 => "Kodemancer can now use its 1 model.",
        _ => "Kodemancer can now use its " + models.ToString(CultureInfo.InvariantCulture) + " models.",
    };

    // Invalid input in the add form (no frame: plain words, inline, nothing saved).
    public const string NameRequired = "Give it a short name, like openrouter.";
    public const string NameInvalid = "Use letters, digits, dots, dashes or underscores, up to 64.";
    public const string NameTaken = "Another AI service has this name.";
    public const string AddressInvalid = "Enter a web address that starts with http:// or https://.";
    public const string ModelRequired = "Kodemancer has no model list for this service. Type the name of one model to test it.";

    // Where your keys live (gap2/SettingsConnection side card).
    public const string KeysLiveTitle = "Where your keys live";
    public const string KeysLiveBody = "Only in Windows Credential Manager. They never go into project files, logs or test results, and Kodemancer never shows them again.";

    // Test failures and key problems (gap2/SettingsStates A and B): one sentence and one action each.
    public static string RefusedTitle(string service) => service + " refused the key";
    public const string RefusedBody = "Check that you copied the whole key. Your previous key stays saved until you replace it.";
    public const string UnreachableTitle = "Kodemancer could not reach that address";
    public const string UnreachableBody = "Nothing answered at the address you typed.";
    public const string EditTheAddress = "Edit the address";
    public const string NoCreditTitle = "The key works, but the account is out of credit";
    public static string NoCreditBody(string service) => "Add credit on the " + service + " website, then test again.";
    public const string TestAgain = "Test again";
    public static string FailedTitle(string service) => service + " did not answer as expected";
    public const string FailedBody = "Nothing was changed. Test again in a moment.";
    public const string NotSavedTitle = "Windows did not save the key";
    public const string NotSavedBody = "Nothing was stored anywhere else. The key is still in the box so you can try again.";
    public const string TryAgain = "Try again";
    public static string MissingTitle(string service) => "The " + service + " key is missing";
    public const string MissingBody = "It was removed from Windows, maybe by hand. Work that uses it waits until you add it again.";
    public const string AddTheKey = "Add the key";
    public const string CannotKeepTitle = "This Windows session cannot keep keys";
    public const string CannotKeepBody = "Kodemancer stores keys only in Windows, never in files. Sign in to Windows normally and open Kodemancer again.";
    public const string KeyEmpty = "Paste the key first.";
    public const string KeyTooLong = "This key is longer than Windows allows.";
    public const string KeyShapeOdd = "Saved. This key does not look like the ones this service usually gives; the test says whether it works.";
    public const string NotSavedConfig = "This change could not be saved, so nothing changed.";

    // How features run (main/Settings).
    public const string HowFeaturesRun = "How features run";
    public const string HowFeaturesRunIntro = "For this project. Each feature can switch on its board lane.";
    public const string Guided = "Guided";
    public const string Default = "Default";
    public const string GuidedBody = "You approve each plan. Tested work is added on its own; you are asked when something needs you.";
    public const string Autonomous = "Autonomous";
    public const string AutonomousBody = "It runs on its own and makes the small decisions itself. It stops at your spending limit.";
    public const string OpenAProject = "Open a project to choose.";
    public const string ModeNotSaved = "This choice could not be saved, so nothing changed.";

    // Spending limits (main/Settings). Owner, 2026-12-10: empty is "No limit", the default.
    public const string SpendingLimits = "Spending limits";
    public const string SpendingLimitsIntro = "Real money, as the AI services charge it. Work stops before a limit is passed and asks you.";
    public const string ForEachTask = "For each task";
    public const string ForEachFeature = "For each feature";
    public const string NoLimit = "No limit";

    /// <summary>"The most a task has cost so far: $1.71".</summary>
    public static string MostATaskCost(string usd) => "The most a task has cost so far: " + usd;

    /// <summary>"Export invoices as CSV: $4.87 so far".</summary>
    public static string FeatureSoFar(string feature, string usd) => feature + ": " + usd + " so far";

    public const string ChangedElsewhere = "These settings were changed in another window, so nothing was saved. Open Settings again to see them.";
    public const string LimitsDamagedTitle = "This project's settings file is damaged";
    public const string LimitsDamagedBody = "Until it is fixed, nothing is saved over it and the limits in it are not used.";
    public const string LimitsResetTitle = "This project's settings file was damaged";
    public const string LimitsResetBody = "Kodemancer kept a copy of it in the same folder and kept the limits it could still read. Some could not be read, so nothing is built until you set your limits again here.";

    public static string LimitsNoticeTitle(bool reset) => reset ? LimitsResetTitle : LimitsDamagedTitle;

    public static string LimitsNoticeBody(bool reset) => reset ? LimitsResetBody : LimitsDamagedBody;

    public const string LimitsNeedProject = "Limits are kept per project. Open a project to set them.";

    // Advanced (main/Settings).
    public const string Advanced = "Advanced";
    public const string AdvancedIntro = "For people who want to fine-tune. The defaults work.";
    public const string WhichAiDoesWhat = "Which AI does what";
    public const string WhichAiDoesWhatBody = "Planning, building, quick tasks and reviews";
    public const string WhichAiMissing = "Choose which AI plans, builds and checks your work";
    public const string Commands = "Commands the AI may run without asking";

    /// <summary>"12 commands" / "1 command".</summary>
    public static string CommandCount(int count) => count == 1 ? "1 command" : count.ToString(CultureInfo.InvariantCulture) + " commands";

    public const string Supervised = "Supervised mode";
    public const string SupervisedBody = "Approve every delivery yourself, for features that run Guided";
    public const string SupervisedWhileAutonomous = "This project runs Autonomous, which comes first. Choose Guided to use Supervised mode.";
    public const string Back = "Back to Settings";

    // Appearance (not drawn in the frame; owner Q2: Dark by default, Light, System).
    public const string Appearance = "Appearance";
    public const string Theme = "Theme";
    public const string Dark = "Dark";
    public const string Light = "Light";
    public const string SystemTheme = "Same as Windows";
    public const string AppearanceNotSaved = "Changed for now, but it could not be saved for the next start.";
    public const string ReduceMotion = "Reduce motion";
    public const string ReduceMotionBody = "Fades instead of movement. Windows' own setting is followed too.";

    // About (main/Settings).
    public const string About = "About";
    public const string ForWindows = "Kodemancer for Windows";
    public const string Tagline = "The coding agent that proves what it delivered.";
    public const string LockupName = "Kodemancer, a TM Dev Lab solution";
    public const string ProductName = "Kodemancer";
    public const string ByTmDevLab = "A TM Dev Lab solution";

    // The confirm tick's Narrator line (premium bar 5): said once per save.
    public const string Saved = "Saved";
}
