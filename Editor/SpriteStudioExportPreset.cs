using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>Export settings kept as an asset, so that a character is always exported the same way.</summary>
    [CreateAssetMenu(menuName = "SpriteStudio Export Preset")]
    public class SpriteStudioExportPreset : ScriptableObject
    {
        public SpriteStudioExportSettings settings = new SpriteStudioExportSettings();
    }
}
