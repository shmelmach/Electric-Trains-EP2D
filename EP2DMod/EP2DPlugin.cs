using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

[BepInPlugin("local.electrictrains.ep2d", "EP2D Passenger Train", "1.9.0")]
public sealed class EP2DPlugin : BaseUnityPlugin
{
    internal const string Id = "EP2D";
    private const string Donor = "M_ed4m_v6";
    // between_wagon_distance в FreeTrain/FreeTrainForMenu равен 0.4 м — половина зазора между слотами вагонов.
    private const float HalfWagonGap = 0.2f;
    private static EP2DPlugin instance;
    private static ObjModel[] models;
    private static readonly Dictionary<string, GameObject> Markers = new Dictionary<string, GameObject>();

    private void Awake()
    {
        instance = this;
        var directory = Path.Combine(Paths.GameRootPath, "Models", "assets", "immersiverailroading", "models", "rolling_stock", "zeotq_ep2d");
        if (!new[] { 379, 380, 381 }.All(i => File.Exists(Path.Combine(directory, $"zeotq_ep2d_62_{i}.obj"))))
        {
            Logger.LogWarning("EP2D model files are missing: " + directory);
            return;
        }
        ObjModel.Directory = directory;
        var harmony = new Harmony("local.electrictrains.ep2d");
        try
        {
            var load = typeof(Resources).GetMethods()
                .Single(m => m.Name == "Load" && !m.IsGenericMethod && m.GetParameters().Length == 1
                    && m.GetParameters()[0].ParameterType == typeof(string));
            harmony.Patch(load, prefix: new HarmonyMethod(typeof(EP2DPlugin), nameof(LoadPrefix)));
            var instantiate = typeof(Object).GetMethod("Instantiate", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                null, new[] { typeof(Object) }, null);
            harmony.Patch(instantiate, prefix: new HarmonyMethod(typeof(EP2DPlugin), nameof(InstantiatePrefix)));
            harmony.Patch(Method(typeof(FreePlay_Menu), "LoadTrainsJSON"),
                postfix: new HarmonyMethod(typeof(EP2DPlugin), nameof(RegisterMenu)));
            harmony.Patch(Method(typeof(FreePlay_Menu), "set_train_model"),
                postfix: new HarmonyMethod(typeof(EP2DPlugin), nameof(ShowLength)));
            harmony.Patch(Method(typeof(controls), "Start"),
                postfix: new HarmonyMethod(typeof(EP2DPlugin), nameof(RegisterGame)));
            harmony.Patch(Method(typeof(controls), "AddTrainButtonClick"),
                prefix: new HarmonyMethod(typeof(EP2DPlugin), nameof(AddTrainPrefix)));
            harmony.Patch(Method(typeof(FreeTrainForMenu), "set_texture"),
                prefix: new HarmonyMethod(typeof(EP2DPlugin), nameof(PreviewLivery)));
            harmony.Patch(Method(typeof(FreeTrain), "set_texture"),
                postfix: new HarmonyMethod(typeof(EP2DPlugin), nameof(TrainLivery)));
            harmony.Patch(Method(typeof(MainTrain), "set_texture"),
                postfix: new HarmonyMethod(typeof(EP2DPlugin), nameof(MainLivery)));
            Logger.LogInfo("EP2D passenger train registered for Free Play (0 points, addable in game)");
        }
        catch (Exception error)
        {
            harmony.UnpatchSelf();
            Logger.LogError(error);
        }
    }

    private static System.Reflection.MethodInfo Method(Type type, string name) =>
        type.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.DeclaredOnly).Single(m => m.Name == name);

    // Resources.Load("EP2D") не должен создавать живой поезд в сцене: игра сразу делает
    // Object.Instantiate(результат). Возвращаем неактивный маркер-заглушку, а настоящий
    // поезд собираем в prefix'е Instantiate — тогда в сцене никогда не появляется лишний
    // активный клон с тегом "train" (иначе controls.Start видит два поезда и падает).
    private static bool LoadPrefix(string path, ref Object __result)
    {
        if (path == null || !ObjModel.Formations.ContainsKey(path)) return true;
        if (!Markers.TryGetValue(path, out var marker) || marker == null)
        {
            marker = new GameObject(path + "_ResourceMarker");
            Object.DontDestroyOnLoad(marker);
            marker.SetActive(false);
            Markers[path] = marker;
        }
        __result = marker;
        return false;
    }

    private static bool InstantiatePrefix(Object original, ref Object __result)
    {
        foreach (var item in Markers)
        {
            if (!ReferenceEquals(original, item.Value)) continue;
            __result = BuildTrain(item.Key, ObjModel.Formations[item.Key]);
            return false;
        }
        return true;
    }

    private static Object BuildTrain(string resource, int[] formation)
    {
        // FreeTrain.Awake caches the rigidbodies and doors. Finish the consist first.
        var staging = new GameObject("EP2D staging");
        staging.SetActive(false);
        GameObject train;
        Renderer[] donorRenderers;
        try
        {
            train = Object.Instantiate((GameObject)Resources.Load(Donor), staging.transform, false);
            var root = train.transform;
            if (root.childCount != 6)
                throw new InvalidOperationException("Unexpected ED4M wagon count: " + root.childCount);
            var frontMotor = root.GetChild(1);
            var trailer = root.GetChild(2);
            var rearMotor = root.GetChild(4);
            // Keep both cab/motor pairs. Replace only the intervening donor cars.
            root.GetChild(3).SetParent(staging.transform, false);
            trailer.SetParent(staging.transform, false);
            for (int i = 2; i < formation.Length - 2; i++)
            {
                var template = formation[i] == 2 ? trailer :
                    (i < formation.Length / 2 ? frontMotor : rearMotor);
                var car = Object.Instantiate(template, root, false);
                car.name = template.name + " (" + (i - 1) + ")";
                car.SetSiblingIndex(i);
            }
            // Detaching activates the train. TrainCollisionMain.Awake then creates
            // minimap_cube for each car. Only hide renderers from the inactive prefab.
            donorRenderers = train.GetComponentsInChildren<Renderer>(true);
            root.SetParent(null, false);
        }
        finally
        {
            Object.Destroy(staging);
        }
        try
        {
            if (models == null) models = new[] { ObjModel.Load(379), ObjModel.Load(380), ObjModel.Load(381) };
            var count = train.transform.childCount;
            // The track beam is a mesh under Light/projector, switched by TrainCollisionMain.
            // Keep its original switching and material. Only EP2D supplies the visible lenses.
            var beams = new HashSet<Renderer>();
            foreach (Transform car in train.transform)
            {
                var projector = car.Find("parent/Light/projector");
                if (projector != null)
                    beams.UnionWith(projector.GetComponentsInChildren<Renderer>(true));
            }
            if (beams.Count != 2)
                instance.Logger.LogWarning($"EP2D expected two native track beams, found {beams.Count}");
            foreach (var renderer in donorRenderers)
            {
                if (renderer == null || beams.Contains(renderer)) continue;
                renderer.forceRenderingOff = true;
                renderer.enabled = false;
            }
            var collisions = new TrainCollisionMain[count];
            var lengths = new float[count];
            for (var i = 0; i < count; i++)
            {
                var wagon = train.transform.GetChild(i);
                var collision = wagon.GetComponent<TrainCollisionMain>();
                if (collision == null)
                {
                    instance.Logger.LogWarning($"EP2D wagon {i} '{wagon.name}' has no TrainCollisionMain, skipped");
                    continue;
                }
                collisions[i] = collision;
                lengths[i] = collision.first_axis + collision.second_axis + collision.third_axis;
            }
            for (var i = 0; i < count; i++)
            {
                var collision = collisions[i];
                if (collision == null) continue;
                var wagon = train.transform.GetChild(i);
                var model = models[formation[i]];
                var mount = wagon.Find("parent") ?? wagon;
                var visual = new GameObject(Id);
                visual.transform.SetParent(mount, false);
                visual.layer = mount.gameObject.layer;
                // Корень вагона игра ставит на первую ось, а его слот длиной first+second+third
                // идёт от -first_axis до second_axis+third_axis относительно корня. Соседние слоты
                // разделяет between_wagon_distance = 0.4 м. Масштабируем и сдвигаем визуал так,
                // чтобы гармошки соседних вагонов сошлись в середине межвагонного промежутка
                // (у головного вагона нос ставится к краю слота), а не по торчащим сцепкам.
                var length = lengths[i];
                var hasPrev = i > 0 && collisions[i - 1] != null;
                var hasNext = i < count - 1 && collisions[i + 1] != null;
                var front = hasPrev ? (length + lengths[i - 1]) / 4f + HalfWagonGap : length / 2f;
                var back = hasNext ? (length + lengths[i + 1]) / 4f + HalfWagonGap : length / 2f;
                var span = model.BackCouple - model.FrontCouple;
                var scale = span > 0.1f ? (front + back) / span : (length > 0.1f ? length / model.Length : 1f);
                var flipped = i > (count - 1) / 2;
                var pivot = flipped ? -front + scale * model.BackCouple : -front - scale * model.FrontCouple;
                var slotCenter = (collision.second_axis + collision.third_axis - collision.first_axis) / 2f;
                visual.transform.localPosition = new Vector3(0, 0, slotCenter + pivot);
                visual.transform.localScale = new Vector3(scale, scale, scale);
                if (flipped) visual.transform.localRotation = Quaternion.Euler(0, 180f, 0);
                visual.AddComponent<EP2DWagon>().Setup(collision, model);
            }
            train.name = resource;
        }
        catch (Exception error)
        {
            instance.Logger.LogError("Could not apply EP2D models: " + error);
        }
        return train;
    }

    private static void PreviewLivery(FreeTrainForMenu __instance, int __0) =>
        ApplyLivery(__instance, __0);

    private static void TrainLivery(FreeTrain __instance)
    {
        if (!__instance.base_train) ApplyLivery(__instance, __instance.texture_version);
    }

    private static void MainLivery(MainTrain __instance)
    {
        if (__instance.base_train) ApplyLivery(__instance, __instance.texture_version);
    }

    private static void ApplyLivery(Component train, int version)
    {
        if (version < 1 || version > ObjModel.Swatches.Length) return;
        foreach (var wagon in train.GetComponentsInChildren<EP2DWagon>(true))
            wagon.SetLivery(version);
    }

    private static void ShowLength(GameObject ___train3d, Image ___train_image, Text ___text_points)
    {
        if (___train_image == null || ___text_points == null) return;
        var parent = ___train_image.transform;
        var label = parent.Find("EP2DLength")?.GetComponent<Text>();
        if (___train3d == null || !ObjModel.Formations.TryGetValue(___train3d.name, out var cars))
        {
            if (label != null) label.gameObject.SetActive(false);
            return;
        }
        if (label == null)
        {
            var obj = new GameObject("EP2DLength", typeof(RectTransform), typeof(Text));
            obj.layer = parent.gameObject.layer;
            obj.transform.SetParent(parent, false);
            label = obj.GetComponent<Text>();
            label.font = ___text_points.font;
            label.color = ___text_points.color;
            label.raycastTarget = false;
            label.alignment = TextAnchor.MiddleCenter;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 9;
            label.resizeTextMaxSize = 26;
            var rect = label.rectTransform;
            rect.anchorMin = new Vector2(.1f, .8f);
            rect.anchorMax = new Vector2(.9f, 1f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
        label.text = "ЭП2Д · " + cars.Length + (cars.Length == 4 ? " вагона" : " вагонов");
        label.gameObject.SetActive(true);
    }

    private static void RegisterMenu(FreePlay_Menu __instance)
    {
        try
        {
            var entries = __instance.trains?.train;
            if (entries == null) return;
            var donor = entries.FirstOrDefault(t => t.name == Donor);
            if (donor == null) return;
            var result = entries.ToList();
            var insert = result.FindLastIndex(t => t.type == donor.type) + 1;
            foreach (var resource in ObjModel.Formations.Keys)
            {
                if (result.Any(t => t.name == resource)) continue;
                result.Insert(insert++, new FreePlay_Menu.Train
                {
                    name = resource,
                    basename = resource,
                    type = donor.type,
                    powertype = donor.powertype,
                    speed = donor.speed,
                    power = donor.power,
                    brake = donor.brake,
                    missioncomplete = 0,
                    color = ObjModel.Swatches.ToList(),
                    color_order = new List<int> { 1, 2, 3 },
                    paid_from = 4,
                    paid_for_money_from = 3,
                    cost = new List<int> { 0, 0, 0 }
                });
            }
            __instance.trains.train = result.ToArray();
        }
        catch (Exception error)
        {
            instance.Logger.LogError("Could not register EP2D in the menu: " + error);
        }
    }

    private static void RegisterGame(controls __instance)
    {
        try
        {
            var tr = Traverse.Create(__instance);
            var list = tr.Field("trainsFromJSON").GetValue<controls.Trains>();
            if (list?.train == null) return;
            var donor = list.train.FirstOrDefault(t => t.name == Donor);
            if (donor == null) return;
            var result = list.train.ToList();
            var insert = result.FindLastIndex(t => t.type == donor.type) + 1;
            foreach (var resource in ObjModel.Formations.Keys)
            {
                if (result.Any(t => t.name == resource)) continue;
                result.Insert(insert++, new controls.Train
                {
                    name = resource,
                    basename = resource,
                    type = donor.type,
                    powertype = donor.powertype,
                    speed = donor.speed,
                    power = donor.power,
                    brake = donor.brake,
                    missioncomplete = 0,
                    color = ObjModel.Swatches.ToList(),
                    color_order = new List<int> { 1, 2, 3 },
                    paid_from = 4,
                    paid_for_money_from = 3,
                    cost = new List<int> { 0, 0, 0 }
                });
            }
            list.train = result.ToArray();
        }
        catch (Exception error)
        {
            instance.Logger.LogError("Could not register EP2D in the in-game train list: " + error);
        }
    }

    // В панели M добавление любого неметропоезда стоит очки; ЭП2Д должен добавляться бесплатно.
    private static bool AddTrainPrefix(controls __instance)
    {
        try
        {
            var tr = Traverse.Create(__instance);
            var list = tr.Field("trainsFromJSON").GetValue<controls.Trains>();
            var index = tr.Field("currentTrainFromJSON").GetValue<int>();
            if (list?.train == null || index < 0 || index >= list.train.Length || !ObjModel.Formations.ContainsKey(list.train[index].name ?? "")) return true;
            if (tr.Field("add_train_running").GetValue<bool>()) return false;
            var added = tr.Field("addedTrainFromJSONGameobject").GetValue<GameObject>();
            if (added == null) return true;
            var freeDistance = tr.Field("freeDistance").GetValue<float>();
            tr.Field("wasLockedByMoney").SetValue(false);
            var audio = tr.Field("audiomanager").GetValue<AudioManager>();
            if (audio != null) audio.Play_UI_Sound_Unpaused(audio.menu_click);
            if (freeDistance > added.GetComponent<FreeTrain>().calculate_train_length())
            {
                tr.Method("AddTrainSuccess").GetValue();
            }
            else
            {
                ScreenMessages.SM.AddScreenMessage(LocalDictionary.dictionary["message_notenoughspace"], 1, 5f, add_to_message_history: true);
            }
            return false;
        }
        catch (Exception error)
        {
            instance.Logger.LogWarning("EP2D free add failed, fallback to default flow: " + error.Message);
            return true;
        }
    }
}

internal sealed class EP2DWagon : MonoBehaviour
{
    private TrainCollisionMain wagon;
    private ObjModel.Part[] parts;
    private MeshRenderer[] renderers;
    private GameObject white, red;
    private bool lit;
    private int livery = 1;

    internal void SetLivery(int version)
    {
        livery = version;
        for (int i = 0; i < parts.Length; i++)
            renderers[i].sharedMaterials = parts[i].ForLivery(version, lit);
    }

    private float last = -1;
    private int lastSide;

    internal void Setup(TrainCollisionMain source, ObjModel model)
    {
        wagon = source;
        if (model.Arms != null)
        {
            arms = Attach("Pantograph arms", model.Arms).transform;
            collector = Attach("Contact strip", model.Collector).transform;
        }
        AlignHeight(model);
        parts = model.Parts;
        renderers = new MeshRenderer[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            renderers[i] = Attach(i == 0 ? "Body" : "Doors " + i, parts[i]);
        if (model.HeadLights == null) return;

        projector = transform.parent.Find("Light/projector");
        lampCenter = model.HeadlightCenter;
        UpdateBeam();

        white = Attach("Headlights", model.HeadLights).gameObject;
        red = Attach("Tail lights", model.TailLights).gameObject;
        white.SetActive(false);
        red.SetActive(false);
    }

    private Transform arms, collector, projector;
    private Vector3 lampCenter;

    private void AlignHeight(ObjModel geometry)
    {
        float scale = transform.localScale.y;
        var pos = transform.localPosition;
        pos.y = geometry.BodyY(scale);
        transform.localPosition = pos;
        if (arms != null)
        {
            float dy = geometry.CollectorShift(scale, pos.y);
            float stretch = 1f + dy / (ObjModel.ArmEnd - ObjModel.ArmBase);
            arms.localScale = new Vector3(1f, stretch, 1f);
            arms.localPosition = new Vector3(0, ObjModel.ArmBase * (1f - stretch), 0);
            collector.localPosition = new Vector3(0, dy, 0);
        }
    }

    private void UpdateBeam()
    {
        if (projector != null)
        {
            // The native mesh starts at its pivot and extends along -Z. Keep it under
            // Light for switching, but use the scaled, rotated EP2D cab as its reference.
            var origin = transform.TransformPoint(lampCenter);
            projector.localPosition = projector.parent.InverseTransformPoint(origin);
            // The central ridge rises by 3 degrees. Aim its far tip just above rail level.
            float height = transform.parent.InverseTransformPoint(origin).y;
            float down = 3f + Mathf.Atan2(height - .25f, 80f) * Mathf.Rad2Deg;
            projector.rotation = transform.rotation * Quaternion.Euler(-down, 0, 0);
        }
    }

    private MeshRenderer Attach(string label, ObjModel.Part part)
    {
        var obj = new GameObject(label);
        obj.layer = gameObject.layer;
        obj.transform.SetParent(transform, false);
        obj.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
        var renderer = obj.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = part.Materials;
        return renderer;
    }

    private bool Signal(int slot)
    {
        var lights = wagon.lights;
        return lights != null && slot < lights.Length && lights[slot] != null && lights[slot].gameObject.activeSelf;
    }

    private void LateUpdate()
    {
        if (wagon == null || parts == null) return;
        if (white != null)
        {
            // TrainCollisionMain slots 0/1 are white, 2/3 are red, in either direction.
            bool head = Signal(0) || Signal(1);
            bool tail = !head && (Signal(2) || Signal(3));
            if (white.activeSelf != head) white.SetActive(head);
            if (red.activeSelf != tail) red.SetActive(tail);
        }
        if (lit != wagon.insidelight_status)
        {
            lit = wagon.insidelight_status;
            SetLivery(livery);
        }
        float t = Mathf.Clamp01(wagon.door_anim);
        // TrainCollisionMain uses -X for station side +1. Account for the rear half's rotation.
        int side = -wagon.station_side_cur * (transform.localRotation.eulerAngles.y > 90 ? -1 : 1);
        if (t == last && side == lastSide) return;
        last = t;
        lastSide = side;
        for (int i = 1; i < parts.Length; i++)
            renderers[i].transform.localPosition = parts[i].Offset(t, side);
    }
}
