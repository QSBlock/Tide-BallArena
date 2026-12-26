using UnityEditor;
using UnityEngine;

/// <summary>
/// Assets/Resources/Art 下的贴图统一导入设置。
/// 为什么要它：_art_gen.py 直接往 Assets 里写 PNG，Unity 会用「默认」设置导入，
/// 法线图会被当成 sRGB 贴图（表面质感会发灰发脏），FX 贴图也会带 mipmap 拉丝。
/// 这个 Postprocessor 在导入时按文件名自动分流，重建/重新生成贴图都不用再手动点。
/// </summary>
public class ArtImportSettings : AssetPostprocessor
{
    const string Root = "/Resources/Art/";

    void OnPreprocessTexture()
    {
        string path = assetPath.Replace('\\', '/');
        if (!path.Contains(Root)) return;

        var imp = assetImporter as TextureImporter;
        if (imp == null) return;

        string file = System.IO.Path.GetFileNameWithoutExtension(assetPath);

        if (file.EndsWith("Normal"))
        {
            imp.textureType = TextureImporterType.NormalMap;
            imp.sRGBTexture = false;
        }
        else
        {
            imp.textureType = TextureImporterType.Default;
            imp.sRGBTexture = true;
        }

        imp.alphaIsTransparency = true;
        imp.mipmapEnabled = true;
        imp.wrapMode = file.StartsWith("Fx") ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
        imp.filterMode = FilterMode.Trilinear;
        imp.maxTextureSize = 1024;
        imp.anisoLevel = 2;
        imp.textureCompression = TextureImporterCompression.CompressedHQ;
    }
}
