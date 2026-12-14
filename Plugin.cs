using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;

namespace HermitBug
{
    [BepInPlugin("keegzcade.hermitbug", "HermitBug", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Sprite Front, Back, AngryFront, AngryBack, Heart, Star;
        internal static AudioClip[] Chitters;
        internal static ConfigEntry<bool> ScuttleTrail;

        private void Awake()
        {
            string dir = Path.GetDirectoryName(Info.Location);
            Front = LoadSprite("front.png");
            Back = LoadSprite("back.png");

            AngryFront = LoadSprite("front_angry.png");
            AngryBack = LoadSprite("back_angry.png");

            // Players choose whether they want the scuttle trail.
            ScuttleTrail = Config.Bind("Effects", "ScuttleTrail", false,
                "Set to true for a trail of hearts and stars.");
            Heart = MakeShape(IsHeart, new Color(1f, 0.35f, 0.6f));
            Star = MakeShape(IsStar, new Color(1f, 0.85f, 0.2f));

            // Chirps work right away. WAV files, if any, replace them.
            Chitters = new[] { MakeChirp(1800f), MakeChirp(2200f), MakeChirp(2600f) };

            new Harmony("keegzcade.hermitbug").PatchAll();
            Logger.LogInfo("HermitBug visual plugin initialized");

            // Let Unity process the web requests across frames. Blocking the
            // main thread here can prevent UnityWebRequest from ever finishing.
            StartCoroutine(LoadChitters(dir));
        }

        // Reads a PNG that was packed into the DLL at build time.
        private Sprite LoadSprite(string name)
        {
            byte[] data;
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) { Logger.LogWarning("Not embedded: " + name); return null; }
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    data = memory.ToArray();
                }
            }
            var tex = new Texture2D(2, 2);
            tex.LoadImage(data);
            // Pivot at bottom centre so the crab stands on the floor.
            // Pixels-per-unit = image height, so the sprite is 1 unit tall.
            return Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                 new Vector2(0.5f, 0f), tex.height);
        }

        // Draws a small shape in code, so no extra PNG is needed.
        private static Sprite MakeShape(System.Func<float, float, bool> inside, Color color)
        {
            const int size = 32;
            var tex = new Texture2D(size, size);
            for (int x = 0; x < size; x++)
                for (int y = 0; y < size; y++)
                {
                    // u and v run from -1 to 1 across the picture.
                    float u = (x + 0.5f) / size * 2f - 1f;
                    float v = (y + 0.5f) / size * 2f - 1f;
                    tex.SetPixel(x, y, inside(u, v) ? color : Color.clear);
                }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size),
                                 new Vector2(0.5f, 0.5f), size);
        }

        private static bool IsHeart(float u, float v)
        {
            float x = u * 1.3f, y = v * 1.3f;
            float a = x * x + y * y - 1f;
            return a * a * a - x * x * y * y * y <= 0f;
        }

        private static bool IsStar(float u, float v)
        {
            // Distance from the centre to a five-pointed star's edge.
            float angle = Mathf.Repeat(Mathf.Atan2(u, v), Mathf.PI * 0.4f);
            if (angle > Mathf.PI * 0.2f) angle = Mathf.PI * 0.4f - angle;
            const float outer = 1f, inner = 0.45f;
            float ix = inner * Mathf.Cos(Mathf.PI * 0.2f);
            float iy = inner * Mathf.Sin(Mathf.PI * 0.2f);
            float px = Mathf.Sqrt(u * u + v * v) * Mathf.Cos(angle);
            float py = Mathf.Sqrt(u * u + v * v) * Mathf.Sin(angle);
            return (ix - outer) * py - iy * (px - outer) >= 0f;
        }

        // Makes a short double chirp in code.
        private static AudioClip MakeChirp(float pitch)
        {
            const int rate = 44100;
            var samples = new float[rate / 5];
            int half = samples.Length / 2;
            float phase = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float t = (i % half) / (float)half;
                phase += 2f * Mathf.PI * pitch * (1f + 0.5f * t) / rate;
                samples[i] = Mathf.Sin(phase) * Mathf.Sin(Mathf.PI * t) * 0.6f;
            }
            var clip = AudioClip.Create("chirp", samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private IEnumerator LoadChitters(string dir)
        {
            string[] files = Directory.GetFiles(dir, "chitter*.wav");
            var clips = new List<AudioClip>();

            foreach (string file in files)
            {
                string uri = new System.Uri(file).AbsoluteUri;
                using (var req = UnityWebRequestMultimedia.GetAudioClip(uri, AudioType.WAV))
                {
                    yield return req.SendWebRequest();

                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        Logger.LogError($"Could not load {file}: {req.error}");
                        continue;
                    }

                    AudioClip clip = DownloadHandlerAudioClip.GetContent(req);
                    if (clip != null) clips.Add(clip);
                }
            }

            if (clips.Count > 0) Chitters = clips.ToArray();
            Logger.LogInfo($"HermitBug loaded with {Chitters.Length} chitter sounds");

            // Also update bugs that spawned while the WAV files were loading.
            foreach (HoarderBugAI bug in FindObjectsOfType<HoarderBugAI>())
                if (bug != null && Chitters.Length > 0)
                    bug.chitterSFX = Chitters;
        }

    }

    [HarmonyPatch(typeof(HoarderBugAI), nameof(HoarderBugAI.Start))]
    internal static class BugStartPatch
    {
        private static void Postfix(HoarderBugAI __instance)
        {
            if (Plugin.Chitters != null && Plugin.Chitters.Length > 0)
                __instance.chitterSFX = Plugin.Chitters;

            if (Plugin.Front != null && Plugin.Back != null &&
                Plugin.AngryFront != null && Plugin.AngryBack != null)
                __instance.gameObject.AddComponent<CrabVisual>().Init(__instance);
        }
    }

    internal class CrabVisual : MonoBehaviour
    {
        private const float Height = 1.2f;   // crab size in game units

        private HoarderBugAI bug;
        private SpriteRenderer sprite;
        private Vector3 lastPos;
        private float nextPuff;

        public void Init(HoarderBugAI owner)
        {
            bug = owner;
            lastPos = owner.transform.position;

            // Hide the bug's model. Layer 14 is the ship radar dot, so keep it.
            // Items the bug carries are not its children, so they stay visible.
            foreach (Renderer r in bug.GetComponentsInChildren<Renderer>(true))
                if (r.gameObject.layer != 14 &&
                    (r is SkinnedMeshRenderer || r is MeshRenderer))
                    r.forceRenderingOff = true;

            var go = new GameObject("HermitCrabSprite");
            go.layer = 19;   // Enemies layer
            go.transform.SetParent(bug.transform, false);
            sprite = go.AddComponent<SpriteRenderer>();
        }

        private void LateUpdate()
        {
            Camera cam = StartOfRound.Instance?.activeCamera;
            if (cam == null || sprite == null) return;

            Transform t = sprite.transform;
            Vector3 toCam = cam.transform.position - bug.transform.position;
            toCam.y = 0f;
            if (toCam.sqrMagnitude < 0.001f) return;

            // Behaviour state 2 is the chase (mad) state.
            bool mad = !bug.isEnemyDead && bug.currentBehaviourStateIndex == 2;
            bool front = Vector3.Dot(bug.transform.forward, toCam) >= 0f;
            sprite.sprite = front
                ? (mad ? Plugin.AngryFront : Plugin.Front)
                : (mad ? Plugin.AngryBack : Plugin.Back);

            // Leave a heart and star trail while moving, more when mad.
            Vector3 moved = bug.transform.position - lastPos;
            lastPos = bug.transform.position;
            moved.y = 0f;
            float speed = moved.magnitude / Mathf.Max(Time.deltaTime, 0.0001f);
            if (Plugin.ScuttleTrail.Value && !bug.isEnemyDead && speed > 0.5f && Time.time >= nextPuff)
            {
                nextPuff = Time.time + (mad ? 0.03f : 0.08f);
                SpawnTrail(cam);
            }

            // Always turn the flat picture toward the camera (stays upright).
            // SpriteRenderer's visible face points along local +Z.
            // Point that face toward the camera.
            t.rotation = Quaternion.LookRotation(toCam);

            Vector3 parent = bug.transform.lossyScale;
            t.localScale = new Vector3(Height / parent.x, Height / parent.y, 1f);

            // Dead crabs flip upside down.
            sprite.flipY = bug.isEnemyDead;
            t.position = bug.transform.position +
                         Vector3.up * (bug.isEnemyDead ? Height : 0f);
        }

        private void SpawnTrail(Camera cam)
        {
            var go = new GameObject("TrailBit");
            go.layer = 19;
            go.transform.position = bug.transform.position +
                new Vector3(Random.Range(-0.4f, 0.4f), 0.05f, Random.Range(-0.4f, 0.4f));
            go.transform.rotation = cam.transform.rotation;
            go.transform.localScale = Vector3.one * Random.Range(0.12f, 0.24f);
            go.AddComponent<SpriteRenderer>().sprite =
                Random.value < 0.5f ? Plugin.Heart : Plugin.Star;
            go.AddComponent<TrailBit>().velocity = new Vector3(
                Random.Range(-0.2f, 0.2f), Random.Range(0.3f, 0.7f), Random.Range(-0.2f, 0.2f));
        }
    }

    internal class TrailBit : MonoBehaviour
    {
        public Vector3 velocity;

        private void Start() => Destroy(gameObject, 0.8f);

        // Float gently upward.
        private void Update() => transform.position += velocity * Time.deltaTime;
    }
}
