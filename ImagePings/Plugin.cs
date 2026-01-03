using BepInEx;
using RoR2;
using UnityEngine;
using UnityEngine.AddressableAssets;
using System.Reflection;
using RoR2.UI;
using MonoMod.Cil;
using Mono.Cecil.Cil;
using System;
using System.Collections.Generic;
using UnityEngine.AddressableAssets.ResourceLocators;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections;
using UnityEngine.Video;
using Path = System.IO.Path;
using UnityEngine.UI;
using RoR2BepInExPack.GameAssetPaths;
using R2API;

namespace ImagePings {
    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    public class ImagePings : BaseUnityPlugin {
        public const string PluginGUID = PluginAuthor + "." + PluginName;
        public const string PluginAuthor = "pseudopulse";
        public const string PluginName = "ImagePings";
        public const string PluginVersion = "1.0.0";
        public static ImagePings instance;
        public static string videoLocation;

        public static BepInEx.Logging.ManualLogSource ModLogger;
        public static GameObject GIFRenderer;
        public static GameObject VideoRenderer;
        public static GameObject ImageRenderer;
        public static Dictionary<string, ImageHandler> ImageCache = new();

        public void Awake() {
            // set logger
            ModLogger = Logger;
            instance = this;

            On.RoR2.Chat.AddMessage_ChatMessageBase += OnMessageSent;

            videoLocation = Assembly.GetExecutingAssembly().Location.Replace("ImagePings.dll", "");

            //

            ImageRenderer = PrefabAPI.InstantiateClone(new(), "IPImageRenderer", false);
            ImageRenderer.AddComponent<RawImage>();
            ImageRenderer.AddComponent<Canvas>((x) => {
                x.renderMode = RenderMode.WorldSpace;
                x.gameObject.layer = LayerIndex.uiWorldSpace.intVal;
            });
            ImageRenderer.AddComponent<Billboard>();
            
            GIFRenderer = PrefabAPI.InstantiateClone(new(), "IPGifRenderer", false);
            GIFRenderer.AddComponent<RawImage>();
            GIFRenderer.AddComponent<GIFRenderer>();
            GIFRenderer.AddComponent<Canvas>((x) => {
                x.renderMode = RenderMode.WorldSpace;
                x.gameObject.layer = LayerIndex.uiWorldSpace.intVal;
            });
            GIFRenderer.AddComponent<Billboard>();

            VideoRenderer = PrefabAPI.InstantiateClone(new(), "IPVideoRenderer", false);
            VideoRenderer.AddComponent<VideoPlayer>();
            VideoRenderer.AddComponent<RawImage>();
            VideoRenderer.AddComponent<VideoRenderer>();
            VideoRenderer.AddComponent<Canvas>((x) => {
                x.renderMode = RenderMode.WorldSpace;
                x.gameObject.layer = LayerIndex.uiWorldSpace.intVal;
            });
            VideoRenderer.AddComponent<Billboard>();
        }

        private void OnMessageSent(On.RoR2.Chat.orig_AddMessage_ChatMessageBase orig, ChatMessageBase message)
        {
            string text = IdentifyURL(message.ConstructChatString());

            if (text == null) {
                goto send;
            }

            try {
                Uri uri = GetURLFromString(text);

                if (uri != null && message is Chat.UserChatMessage) {
                    ImageHandler handler = null;
                    ImageFormat format = CheckImageFormat(text);
                    bool firstGen = false;
                    NetworkUser user = (message as Chat.UserChatMessage).sender.GetComponent<NetworkUser>();
                    Transform target = null;
                    Vector3 offset = Vector3.zero;

                    if (user.masterController && user.masterController.pingerController && user.masterController.pingerController.currentPing.active) {
                        var info = user.masterController.pingerController.currentPing;
                        target = info.targetGameObject?.transform ?? null;
                        offset = info.origin;
                    }
                    else {
                        target = user.GetCurrentBody().transform;
                        offset = user.GetCurrentBody().corePosition;
                    }

                    if (ImageCache.ContainsKey(text)) {
                        handler = ImageCache[text];
                    }
                    else {
                        handler = new();
                        RunCoro(handler.Initialize(format, uri, new ImageHandler.SpawnInfo() { target = target, offset = offset }));
                        firstGen = true;
                        ImageCache.Add(text, handler);
                    }

                    if (!firstGen) {
                        handler.Instantiate(target, offset);
                    }

                    return;
                }
            }
            catch {
                goto send;
            }

            send:
            orig(message);
        }

        public static void RunCoro(IEnumerator coro) {
            instance.StartCoroutine(coro);
        }

        public string IdentifyURL(string message) {
            message = message.Replace("<noparse>", "").Replace("</noparse>", "").Replace("</color>", "");
            string[] parts = message.Split(" ");

            foreach (string part in parts) {
                if (Uri.IsWellFormedUriString(part, UriKind.RelativeOrAbsolute)) {
                    return part;
                }
            }

            return null;
        }

        private Uri GetURLFromString(string text) {
            string[] parts = text.Split(' ');

            for (int i = 0; i < parts.Length; i++) {
                string part = parts[i];

                if (Uri.IsWellFormedUriString(part, UriKind.RelativeOrAbsolute) && CheckImageFormat(text) != ImageFormat.Invalid) {
                    Uri uri = new(part);
                    
                    if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) {
                        return uri;
                    }
                }
            }

            return null;
        }

        private ImageFormat CheckImageFormat(string text) {
            if (text.Contains(".png")) {
                return ImageFormat.PNG;
            }

            if (text.Contains(".jpg")) {
                return ImageFormat.JPG;
            }

            if (text.Contains(".mp4")) {
                return ImageFormat.MP4;
            }

            if (text.Contains(".gif")) {
                return ImageFormat.GIF;
            }

            return ImageFormat.Invalid;
        }
    }

    public class ImageHandler {
        public ImageFormat format;
        public Uri uri;
        public string fileName;
        //
        public Texture2D tex;
        public Uri videoURI;
        public string videoPath;
        public GifFrame[] frames;
        public class SpawnInfo {
            public Transform target;
            public Vector3 offset;
        }
        public IEnumerator Initialize(ImageFormat format, Uri uri, SpawnInfo queuedSpawn = null) {
            this.format = format;
            this.uri = uri;
            ImagePings.ModLogger.LogError("initializing for: " + uri + " of format " + format.ToString());
            fileName = Path.GetFileName(uri.AbsolutePath);
            UnityWebRequest req = UnityWebRequest.Get(uri);
            req.downloadHandler = new DownloadHandlerBuffer();
            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success) {
                ImagePings.ModLogger.LogError("failed to download " + uri);
                ImagePings.ModLogger.LogError(req.result.ToString());
                yield break;
            }

            ImagePings.ModLogger.LogError("received data of length " + req.downloadHandler.data.Length);

            byte[] data = req.downloadHandler.data;

            switch (format) {
                case ImageFormat.PNG:
                case ImageFormat.JPG:
                    ProcessImage(data);
                    break;
                case ImageFormat.MP4:
                    ProcessVideo(data);
                    break;
                case ImageFormat.GIF:
                    ProcessGIF(data);
                    break;
            }

            if (queuedSpawn != null) {
                Instantiate(queuedSpawn.target, queuedSpawn.offset);
            }
        }

        public void ProcessImage(byte[] data) {
            tex = new Texture2D(0, 0);
            tex.LoadImage(data);
        }

        public void ProcessVideo(byte[] data) {
            videoPath = Path.Combine(ImagePings.videoLocation, fileName);
            File.WriteAllBytes(videoPath, data);
            videoURI = new Uri(videoPath);
        }

        public void ProcessGIF(byte[] data) {
            List<GifFrame> frames = new();
            using (var decoder = new MG.GIF.Decoder(data)) {
                var img = decoder.NextImage();

                while (img != null) {
                    GifFrame frame = new();
                    frame.tex = img.CreateTexture();
                    frame.frameTime = (float)img.Delay / 1000f;
                    frames.Add(frame);

                    img = decoder.NextImage();
                }
            }

            this.frames = frames.ToArray();
        }

        public void Cleanup() {
            if (videoPath != null) {
                if (File.Exists(videoPath)) {
                    File.Delete(videoPath);
                }
            }
        }

        public void Instantiate(CharacterBody target) {

        }

        public void Instantiate(Transform target, Vector3 offset) {
            GameObject renderer = null;

            switch (format) {
                case ImageFormat.PNG:
                case ImageFormat.JPG:
                    renderer = GameObject.Instantiate(ImagePings.ImageRenderer);
                    if (target) renderer.transform.SetParent(target);
                    renderer.transform.position = offset;
                    renderer.GetComponent<RawImage>().texture = tex;
                    break;
                case ImageFormat.MP4:
                    renderer = GameObject.Instantiate(ImagePings.VideoRenderer);
                    if (target) renderer.transform.SetParent(target);
                    renderer.transform.position = offset;
                    renderer.GetComponent<VideoRenderer>().uri = videoURI.ToString();
                    break;
                case ImageFormat.GIF:
                    renderer = GameObject.Instantiate(ImagePings.GIFRenderer);
                    if (target) renderer.transform.SetParent(target);
                    renderer.transform.position = offset;
                    renderer.GetComponent<GIFRenderer>().frames = frames;
                    break;
            }

            if (renderer) {
                renderer.transform.localScale = new Vector3(0.08f, 0.08f, 0.08f);
                renderer.GetComponent<RectTransform>((x) => {
                    renderer.transform.localPosition += new Vector3(0f, (new Bounds(Vector3.zero, x.sizeDelta).extents.y / 2) * 0.25f, 0f);
                });
                renderer.AddComponent<DestroyOnTimer>((x) => {
                    x.duration = 5f;
                });
            }
        }
    }

    public class VideoRenderer : MonoBehaviour {
        public string uri;
        public RenderTexture texture;
        public RawImage image;
        public DestroyOnTimer timer;
        public VideoPlayer player;

        public void Start() {
            texture = new RenderTexture(256, 256, 16, RenderTextureFormat.ARGB32);
            texture.Create();
            player = this.GetComponent<VideoPlayer>((x) => {
                x.renderMode = VideoRenderMode.RenderTexture;
                x.targetTexture = texture;
                x.url = uri;
            });
            image = GetComponent<RawImage>();
            image.texture = texture;
            timer = GetComponent<DestroyOnTimer>();
        }

        public void FixedUpdate() {
            if (player && player.length != 0f) {
                timer.duration = (float)player.length;
            }
        }
    }

    public class GIFRenderer : MonoBehaviour {
        public RawImage target;
        public GifFrame[] frames;
        public float stopwatch = 0f;
        public int index = 0;
        public GifFrame current;
        
        public void Start() {
            target = GetComponent<RawImage>();
            current = frames[0];
            target.texture = current.tex;
            stopwatch = current.frameTime;
        }

        public void Update() {
            stopwatch -= Time.deltaTime;
            if (stopwatch <= 0f) {
                Advance();
            }
        }

        public void Advance() {
            index++;
            if (index == frames.Length) {
                index = 0;
            }

            current = frames[index];
            stopwatch = current.frameTime;
            target.texture = current.tex;
        }
    }

    public class GifFrame {
        public Texture2D tex;
        public float frameTime;
    }

    public enum ImageFormat {
        Invalid,
        PNG,
        MP4,
        JPG,
        GIF
    }
}