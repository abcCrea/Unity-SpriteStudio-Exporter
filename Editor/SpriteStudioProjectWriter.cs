using System.IO;
using System.Linq;
using System.Xml;

namespace SpriteStudioExporter
{
    /// <summary>Writes the .sspj file, which lists the animation packs and cell maps and holds project settings.</summary>
    public static class SpriteStudioProjectWriter
    {
        public static string Write(SsCharacter c, string folder, SpriteStudioVersionProfile profile)
        {
            string path = Path.Combine(folder, c.name + ".sspj");
            SpriteStudioXml.Write(path, "SpriteStudioProject", profile.project, x =>
            {
                x.El("name", c.name);
                x.El("exportPath", "");
                x.El("settings", () => Settings(x));
                x.El("animeSettings", () => x.AnimationSettings(c.fps, c.animations[0].frameCount, c.canvasSize, c.canvasPivot));
                x.TexturePacking();
                x.El("cellmapNames", () => { foreach (SsCellMap m in c.cellMaps) x.El("value", m.name + ".ssce"); });
                x.El("animepackNames", () => { foreach (var p in c.Packs) x.El("value", p.name + ".ssae"); });
                x.El("effectFileNames", () => { });
                x.El("lastAnimeFile", c.PackOf(c.animations[0]) + ".ssae");
                x.El("lastAnimeName", c.animations[0].name);
                x.El("lastPart", c.parts[0].name);
                x.El("lastCellMapFile", c.cellMaps[0].name + ".ssce");
                x.El("lastCell", c.cellMaps[0].cells[0].name);
                x.El("lastEffectFile", "");
                x.El("setupmode", 0);
                x.El("expandAnimation", () => { });
            });
            return path;
        }

        private static void Settings(XmlWriter x)
        {
            void Items(string name, string item, string values) => x.El(name, () => { foreach (string v in values.Split(' ')) x.El(item, v); });
            void Flags(string values) { foreach (string[] v in values.Split(' ').Select(e => e.Split('='))) x.El(v[0], v[1]); }

            Flags("animeBaseDirectory= cellMapBaseDirectory= imageBaseDirectory= effectBaseDirectory= exportBaseDirectory=Export queryExportBaseDirectory=1 " +
                  "copyWhenImportImageIsOutside=1 exportAnimeFileFormat=SSAX exportCellMapFileFormat=invalid exportCellMap=0 copyImageWhenExportCellmap=1 " +
                  "ssConverterOptions= player=any strictVer4=0 dontUseMatrixForTransform=0 rootPartFunctionAsVer4=0 interpolateColorBlendAsVer4=1 " +
                  "interpolateVertexOffsetAsVer4=1 restrictXYAsInteger=0 inheritRatesNoKeySave=1");
            Items("availableInterpolationTypes", "item", "none linear hermite bezier acceleration deceleration");
            Items("availableAttributes", "item", "CELL POSX POSY ROTZ SCLX SCLY LSCX LSCY ALPH LALP PRIO HIDE PCOL VERT SIZX SIZY MASK USER IPRM EFCT");
            Items("availableFeatures", "value", "bone effect mask mesh");
            Items("defaultSetAttributes", "item", "POSX POSY ROTZ SCLX SCLY ALPH PRIO HIDE");
            Flags("wrapMode=clamp filterMode=linear interpolationType=linear");
            x.El("renderingSettings", () => Flags(
                "outputFolder= outputType=AVI bgColor=FF606060 addAnimeName=0 addTimeStamp=0 addAlphaChanel=1 imageSizeRatioW=100 imageSizeRatioH=100 " +
                "imageSizeRatioFix=1 imageSizeIsPixcel=1 imageSizeExpansion0=0 imageSizeExpansion1=0 imageSizeExpansion2=0 imageSizeExpansion3=0"));
            x.El("effectSettings", () => x.El("gridSize", 50));
            x.El("cellTags", () => { });
            Flags("useDecimalDigit=2 opacifyOutsideCanvasFrame=1 convertImageToPMA=0 blendImageAsPMA=0 unpremultiplyAlpha=0 vertexAnimeFloat=0");
        }
    }
}
