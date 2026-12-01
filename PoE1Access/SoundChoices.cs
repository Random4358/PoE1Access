using static PoE1Access.Loc;

namespace PoE1Access;

// Sounds chosen to fit the game (asked for 1 Dec 2026: the mod's own menu tick and guide chime
// sounded out of place beside the game's sound design). Each is one of the game's own sounds,
// played from the installed game's FMOD banks (GameSounds), or the mod's own synthesized one.
// Chosen in the settings menu, which plays each as you move through them.
internal static class SoundChoices
{
    private const string UI = "event:/Sound Effects/UI/";

    public static (string Name, string Event)[] Menu => new (string, string)[]
    {
        (T("the mod's own tick", "el clic propio del mod"), null),
        (T("the game's button click", "el clic de botón del juego"), UI + "click_02_down.ogg"),
        (T("the game's click, lighter", "el clic del juego, más ligero"), UI + "click_01_down.ogg"),
        (T("the game's click, deeper", "el clic del juego, más grave"), UI + "click_03_down.ogg"),
        (T("the game's click, short", "el clic del juego, corto"), UI + "click_04_up.ogg"),
        (T("the game's click, soft", "el clic del juego, suave"), UI + "click_05_down.ogg"),
        (T("the map device's selection", "la selección del dispositivo de mapas"), UI + "MapDevice/SelectMod.ogg"),
    };

    public static (string Name, string Event)[] Guide => new (string, string)[]
    {
        (T("the mod's own chime", "el carillón propio del mod"), null),
        (T("the guiding light wisp", "el fuego fatuo guía"), "event:/Sound Effects/MonsterSounds/LeagueAzmeri/GuidingLightWisp/AbsorbingLightSG"),
        (T("the guiding light wisp, fading", "el fuego fatuo guía, apagándose"), "event:/Sound Effects/MonsterSounds/LeagueAzmeri/GuidingLightWisp/EndSG"),
        (T("the ghost lantern's whisper", "el susurro del farol fantasma"), "event:/Sound Effects/Gameplay/Leagues/LeagueDeepwater/Ghostlantern/PointWhisperSG"),
        (T("the ghost lantern's glow", "el brillo del farol fantasma"), "event:/Sound Effects/Gameplay/Leagues/LeagueDeepwater/Ghostlantern/ReplenishLanternSG"),
        (T("a sacred wisp's voice", "la voz de un fuego fatuo sagrado"), "event:/Sound Effects/Skills/SacredWispsSupport/Idle_VocalSG"),
        (T("a wisp flying past", "un fuego fatuo que pasa volando"), "event:/Sound Effects/Microtransactions/4.0/Pets/ChallengeRewardWispPet/Effects/WispMovementShortSG"),
        (T("the light shrine", "el santuario de luz"), "event:/Sound Effects/Shrines/Light_Mono.oggSG"),
    };

    // The banks these come from, loaded when present (a missing one only loses its sounds).
    public static readonly string[] Banks =
    {
        "UI_General.bank", "LeagueAzmeri_GuidingLightWisp.bank", "Ghostlantern.bank",
        "SacredWispsSupport.bank", "ChallengeRewardWispPet.bank", "Shrines.bank",
    };

    public static string Event((string Name, string Event)[] list, int index) =>
        index >= 0 && index < list.Length ? list[index].Event : null;
    public static string Name((string Name, string Event)[] list, int index) =>
        index >= 0 && index < list.Length ? list[index].Name : "";
}
