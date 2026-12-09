namespace TURZX.StarCitizen.Mini;

/// <summary>
/// Ship pictures: the ships folder next to the exe (_fighter.png … and ship-kinds.json from the bridge).
/// Own pictures (AEGS_Gladius.png, AEGS.png, …) go into the same folder.
/// </summary>
internal static class ShipsFolder
{
    internal static string Path_ => Path.Combine(AppContext.BaseDirectory, "ships");
}
