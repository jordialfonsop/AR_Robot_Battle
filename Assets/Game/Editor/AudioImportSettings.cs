using UnityEditor;
using UnityEngine;

namespace ARRB.EditorTools
{
    /// <summary>
    /// Import settings for the generated game audio (tools/audio/make_game_audio.py):
    /// sound effects are decompressed into memory as PCM (instant, gapless loops for the kart sounds);
    /// music stays Vorbis-compressed in memory and loads in the background.
    /// </summary>
    sealed class AudioImportSettings : AssetPostprocessor
    {
        const string Root = "Assets/Game/Audio/Resources/ARRB/";

        // Bump this after changing the settings below: Unity then reimports the clips.
        public override uint GetVersion() => 1;

        void OnPreprocessAudio()
        {
            if (!assetPath.StartsWith(Root)) return;
            var importer = (AudioImporter)assetImporter;
            var settings = importer.defaultSampleSettings;
            if (assetPath.StartsWith(Root + "Music/"))
            {
                settings.loadType = AudioClipLoadType.CompressedInMemory;
                settings.compressionFormat = AudioCompressionFormat.Vorbis;
                settings.quality = 0.6f;
                importer.loadInBackground = true;
            }
            else
            {
                settings.loadType = AudioClipLoadType.DecompressOnLoad;
                settings.compressionFormat = AudioCompressionFormat.PCM;
                importer.forceToMono = true;
                importer.loadInBackground = false;
            }
            settings.sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate;
            settings.preloadAudioData = true;
            importer.defaultSampleSettings = settings;
        }
    }
}
