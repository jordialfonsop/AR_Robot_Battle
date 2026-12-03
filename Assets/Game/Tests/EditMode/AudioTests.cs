using System;
using ARRB.Audio;
using NUnit.Framework;
using UnityEngine;

namespace ARRB.Tests
{
    public class AudioTests
    {
        [Test]
        public void SnakeCaseNames()
        {
            Assert.AreEqual("ui_move", GameAudio.ToSnake("UiMove"));
            Assert.AreEqual("estop", GameAudio.ToSnake("EStop"));
            Assert.AreEqual("robot_connected", GameAudio.FileName(Sfx.RobotConnected));
        }

        [Test]
        public void EverySoundEffectHasAClip()
        {
            foreach (Sfx s in Enum.GetValues(typeof(Sfx)))
            {
                var clip = GameAudio.Clip(s);
                Assert.IsNotNull(clip, $"Resources/ARRB/Sfx/{GameAudio.FileName(s)}.wav");
                Assert.AreEqual(1, clip.channels, $"{s} is mono (it may be played in 3D)");
                Assert.Less(clip.length, 3.5f, $"{s} is a short one-shot");
            }
        }

        [Test]
        public void KartLoopsAndMusicExist()
        {
            foreach (var loop in new[] { "Sfx/kart_engine", "Sfx/kart_skid" })
            {
                var c = GameAudio.LoadClip(loop);
                Assert.IsNotNull(c, loop);
                Assert.AreEqual(1f, c.length, 0.01f, loop);
            }
            foreach (var music in new[] { "Music/music_menu", "Music/music_drive" })
            {
                var c = GameAudio.LoadClip(music);
                Assert.IsNotNull(c, music);
                Assert.AreEqual(2, c.channels, music);
                Assert.Greater(c.length, 30f, music);
            }
        }

        [Test]
        public void EngineLoopIsSeamless()
        {
            var c = GameAudio.LoadClip("Sfx/kart_engine");
            var data = new float[c.samples];
            Assert.IsTrue(c.GetData(data, 0));
            float maxStep = 0;
            for (int i = 1; i < data.Length; i++) maxStep = Mathf.Max(maxStep, Mathf.Abs(data[i] - data[i - 1]));
            Assert.LessOrEqual(Mathf.Abs(data[0] - data[data.Length - 1]), maxStep + 1e-4f, "no click at the loop point");
        }
    }
}
