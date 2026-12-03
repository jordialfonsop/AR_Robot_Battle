using UnityEngine;

namespace ARRB.Visuals
{
    /// <summary>Handles to the animated parts of a generated vehicle.</summary>
    public sealed class VehicleRig
    {
        public GameObject Root;          // placed at the robot's pose (on the floor, +Z forward)
        public Transform Body;           // leans / bobs
        public Transform[] Wheels;       // spin around local X; 0 FL, 1 FR, 2 RL, 3 RR
        public float WheelRadius;
        public float HalfTrack;          // half the distance between left and right wheels
        public Vector3[] RearWheelLocal; // dust spawn points (root space)
        public float Height;
        public Renderer[] Renderers;
    }

    /// <summary>
    /// Builds the cartoony low-poly kart drawn over every robot (virtual or tracked): team-coloured chassis,
    /// glass cockpit dome, yellow bumper and hubcaps, chunky wheels, rear wing and an antenna. Designed at
    /// e-puck size (footprint radius 3.7 cm) and scaled to the robot's footprint.
    /// </summary>
    public static class VehicleFactory
    {
        public const float DesignRadius = 0.037f;

        static readonly Color32 Yellow = LowPolyMesh.Hex(0xFFD23F);
        static readonly Color32 Glass = LowPolyMesh.Hex(0x7FE7FF);
        static readonly Color32 Tyre = LowPolyMesh.Hex(0x2B2D42);
        static readonly Color32 Skirt = LowPolyMesh.Hex(0x3D3B66);
        static readonly Color32 White = LowPolyMesh.Hex(0xFFFFFF);
        static readonly Color32 Light = LowPolyMesh.Hex(0xFFF6B0);

        static Mesh _wheelMesh;

        public static VehicleRig Build(string name, Color team, float footprintRadius, Material material)
        {
            float s = footprintRadius / DesignRadius;
            var rig = new VehicleRig { WheelRadius = 0.018f * s, HalfTrack = 0.041f * s, Height = 0.075f * s };
            rig.Root = new GameObject(name);

            var body = new GameObject("Body");
            body.transform.SetParent(rig.Root.transform, false);
            body.transform.localScale = Vector3.one * s;
            rig.Body = body.transform;
            AddRenderer(body, BodyMesh(team), material);

            if (_wheelMesh == null) _wheelMesh = WheelMesh();
            rig.Wheels = new Transform[4];
            rig.RearWheelLocal = new Vector3[2];
            Vector3[] positions =
            {
                new Vector3(-0.041f, 0.018f, 0.029f), new Vector3(0.041f, 0.018f, 0.029f),
                new Vector3(-0.041f, 0.018f, -0.029f), new Vector3(0.041f, 0.018f, -0.029f),
            };
            for (int i = 0; i < 4; i++)
            {
                var w = new GameObject($"Wheel{i}");
                w.transform.SetParent(rig.Root.transform, false);
                w.transform.localPosition = positions[i] * s;
                w.transform.localScale = Vector3.one * s;
                AddRenderer(w, _wheelMesh, material);
                rig.Wheels[i] = w.transform;
            }
            rig.RearWheelLocal[0] = new Vector3(-0.041f, 0.004f, -0.042f) * s;
            rig.RearWheelLocal[1] = new Vector3(0.041f, 0.004f, -0.042f) * s;
            rig.Renderers = rig.Root.GetComponentsInChildren<Renderer>();
            return rig;
        }

        static void AddRenderer(GameObject go, Mesh mesh, Material material)
        {
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        /// <summary>Body in design units (metres at e-puck size), origin on the floor under the robot centre.</summary>
        public static Mesh BodyMesh(Color team)
        {
            var m = new LowPolyMesh();
            Color32 main = team;
            Color32 dark = Color.Lerp(team, Color.black, 0.35f);
            Color32 bright = Color.Lerp(team, Color.white, 0.35f);

            // skirt + chassis (tapered, so it reads as a car body)
            m.Box(new Vector3(0, 0.017f, 0), new Vector3(0.066f, 0.010f, 0.088f), Skirt);
            m.TaperedBox(new Vector3(0, 0.031f, 0), new Vector3(0.068f, 0, 0.092f), new Vector2(0.056f, 0.070f), 0.018f, main);
            // nose wedge and hood stripe
            m.TaperedBox(new Vector3(0, 0.028f, 0.051f), new Vector3(0.056f, 0, 0.012f), new Vector2(0.044f, 0.006f), 0.012f, bright);
            m.Box(new Vector3(0, 0.0405f, 0.022f), new Vector3(0.012f, 0.002f, 0.030f), White);
            // cockpit dome
            m.Dome(new Vector3(0, 0.040f, -0.006f), 0.021f, 8, 3, Glass, 0.85f);
            m.Prism(new Vector3(0, 0.0405f, -0.006f), Quaternion.identity, 0.0225f, 0.003f, 8, dark, dark);   // dome rim
            // front bumper + headlights
            m.Box(new Vector3(0, 0.020f, 0.050f), new Vector3(0.062f, 0.010f, 0.008f), Yellow);
            m.Box(new Vector3(-0.019f, 0.033f, 0.047f), new Vector3(0.010f, 0.006f, 0.004f), Light);
            m.Box(new Vector3(0.019f, 0.033f, 0.047f), new Vector3(0.010f, 0.006f, 0.004f), Light);
            // rear wing
            m.Box(new Vector3(-0.022f, 0.046f, -0.040f), new Vector3(0.004f, 0.016f, 0.006f), dark);
            m.Box(new Vector3(0.022f, 0.046f, -0.040f), new Vector3(0.004f, 0.016f, 0.006f), dark);
            m.TaperedBox(new Vector3(0, 0.056f, -0.042f), new Vector3(0.074f, 0, 0.018f), new Vector2(0.074f, 0.010f), 0.004f, Yellow);
            // antenna with a ball on top
            m.Box(new Vector3(0.024f, 0.055f, -0.018f), new Vector3(0.002f, 0.030f, 0.002f), Tyre);
            m.Ball(new Vector3(0.024f, 0.071f, -0.018f), 0.005f, 6, bright);
            return m.ToMesh("VehicleBody");
        }

        /// <summary>Chunky wheel around local X: dark octagonal tyre + yellow hubcaps.</summary>
        public static Mesh WheelMesh()
        {
            var m = new LowPolyMesh();
            var axisX = Quaternion.Euler(0, 0, 90);
            m.Prism(Vector3.zero, axisX, 0.018f, 0.012f, 8, Tyre, Tyre);
            m.Prism(Vector3.zero, axisX, 0.008f, 0.0135f, 6, Yellow, Yellow);
            return m.ToMesh("VehicleWheel");
        }

        static Mesh _puffMesh;

        /// <summary>Small low-poly dust ball.</summary>
        public static Mesh PuffMesh()
        {
            if (_puffMesh != null) return _puffMesh;
            var m = new LowPolyMesh();
            m.Ball(Vector3.zero, 0.5f, 6, LowPolyMesh.Hex(0xF4EEE6));
            return _puffMesh = m.ToMesh("Puff");
        }
    }
}
