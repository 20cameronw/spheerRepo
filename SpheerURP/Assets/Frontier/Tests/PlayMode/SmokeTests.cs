using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Frontier.Services;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Frontier.Tests
{
    /// <summary>
    /// Smoke tests that run the real game code in Play mode: the authored database loads, a game state can be created and saved
    /// in an isolated folder, and <see cref="FrontierBootstrap"/> builds the whole session (camera, planet, backdrop, defense, UI
    /// document, world surface) without errors.
    /// </summary>
    public class SmokeTests
    {
        string saveDir;
        string previousOverride;
        GameState previousState;
        HashSet<GameObject> rootsBefore;
        AscensionRulesSO ascensionTestRules;
        bool previousAscensionEnabled;
        IPrefsStore previousTravelPrefs;

        [SetUp]
        public void SetUp()
        {
            previousOverride = GameState.SaveDirectoryOverride;
            previousState = GameState.I;
            previousTravelPrefs = TravelPrefs.Store;
            TravelPrefs.Store = new MemoryPrefsStore();
            saveDir = Path.Combine(Application.temporaryCachePath, "frontier-playmode-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(saveDir);
            GameState.SaveDirectoryOverride = saveDir;
            FrontierRuntime.Clear();
            rootsBefore = new HashSet<GameObject>(SceneManager.GetActiveScene().GetRootGameObjects());
        }

        [TearDown]
        public void TearDown()
        {
            // Write anything pending while the folder still exists (the app component flushes again when it is destroyed at the end of the frame).
            if (FrontierRuntime.Current != null && FrontierRuntime.Current.State != null) FrontierRuntime.Current.State.Flush();
            foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
                if (!rootsBefore.Contains(root)) Object.Destroy(root);
            FrontierRuntime.Clear();
            GameState.SaveDirectoryOverride = previousOverride;
            GameState.I = previousState;
            TravelPrefs.Store = previousTravelPrefs;
            if (ascensionTestRules != null)
            {
                ascensionTestRules.enableAscension = previousAscensionEnabled;
                ascensionTestRules = null;
            }
            try { Directory.Delete(saveDir, true); } catch (IOException) { }
        }

        [UnityTest]
        public IEnumerator MissingResourceChipsRouteToBuildProducerAndPlanetAndExplainServiceAvailability()
        {
            new GameObject("ResourceSourceBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            yield return null;
            var skip = rt.Ui.DebugRoot.Q<Button>("intro-skip");
            if (skip != null)
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = skip; skip.SendEvent(submit); }
            for (int i = 0; i < 240 && rt.Ui.DebugBusy; i++) yield return null;
            Assert.IsFalse(rt.Ui.DebugBusy);
            var wood = rt.Db.FindResource("wood");
            rt.State.backpack.Clear();
            rt.Ui.DebugShop(0);
            yield return null;
            var chip = rt.Ui.DebugRoot.Q<Button>("find-resource-" + wood.id);
            Assert.IsNotNull(chip, "Economy shop costs should expose the real missing-resource control.");
            Assert.IsNotNull(chip.Q<Label>());
            var origin = chip.GetFirstAncestorOfType<FrontierModal>();
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = chip; chip.SendEvent(submit); }
            yield return null;
            var overlay = rt.Ui.DebugRoot.Q("shortage-overlay");
            Assert.IsNotNull(overlay);
            Assert.AreSame(origin, rt.Ui.DebugRoot.Q<FrontierModal>(), "The originating panel stays underneath the overlay.");
            var sheet = overlay.Q(className: "fr-shortage");
            Assert.Less(sheet.resolvedStyle.width, origin.resolvedStyle.width, "Resource help is narrower than a normal panel.");
            var actions = overlay.Q("shortage-actions");
            Assert.AreEqual(FlexDirection.Column, actions.resolvedStyle.flexDirection);
            var sourceAction = overlay.Q<Button>("shortage-build-producer");
            var manualAction = actions.Q<Button>("shortage-manual");
            Assert.IsNotNull(sourceAction);
            Assert.IsNotNull(manualAction);
            foreach (var button in overlay.Query<Button>(className: "fr-btn").ToList())
            {
                Assert.Greater(button.Query<Label>().ToList().Count, 0, "Source actions have visible text.");
            }
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-overlay"));
            Assert.AreSame(origin, rt.Ui.DebugRoot.Q<FrontierModal>(), "Back dismisses only the resource overlay.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = chip; chip.SendEvent(submit); }
            yield return null;
            var produce = rt.Ui.DebugRoot.Q<Button>("shortage-build-producer");
            Assert.IsNotNull(produce);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = produce; produce.SendEvent(submit); }
            yield return null;
            var source = rt.State.FindResourceSource(wood);
            Assert.AreEqual(ResourceSourceKind.Build, source.kind);
            var buildCard = rt.Ui.DebugRoot.Q("shop-structure-" + source.build.id);
            Assert.IsNotNull(buildCard);
            var shopScroll = buildCard.GetFirstAncestorOfType<ScrollView>();
            Assert.IsNotNull(shopScroll);
            yield return null;
            Assert.LessOrEqual(buildCard.worldBound.yMin, shopScroll.contentViewport.worldBound.yMax,
                "The required structure's shop card must scroll into view.");
            rt.State.DebugPlace(source.build, 0);
            yield return null;
            rt.Ui.DebugResourceSource(wood);
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q(className: "fr-popup"));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label =>
                label.text == UiText.Get("structure.header", source.build.LocalizedName.ToUpper(), 1)));
            Assert.AreEqual(0, rt.State.PlanetCount(wood), "Finding materials cannot grant them.");

            var station = rt.Db.StructureOfKind(StructureKind.Refinery);
            rt.State.DebugPlace(station, 1);
            yield return null;
            RecipeSO recipe = null;
            foreach (var candidate in rt.Db.recipes)
                if (candidate.stationId == station.id) { recipe = candidate; break; }
            Assert.IsNotNull(recipe);
            var processed = rt.State.FindResourceSource(recipe.outputs[0].resource);
            Assert.AreEqual(ResourceSourceKind.Structure, processed.kind);
            rt.Ui.DebugResourceSource(recipe.outputs[0].resource);
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("recipe-" + processed.recipe.id));

            ResourceSource remote = null;
            rt.State.RecordMapDiscoveries(new List<PlanetData>(rt.State.universe.AuthoredPlanets).ConvertAll(p => p.Star));
            foreach (var resource in rt.Db.resources)
            {
                var candidate = rt.State.FindResourceSource(resource);
                if (candidate.kind == ResourceSourceKind.Planet) { remote = candidate; break; }
            }
            Assert.IsNotNull(remote);
            var home = rt.State.planet.Id;
            rt.Ui.DebugResourceSource(remote.resource);
            yield return null;
            Assert.AreEqual(remote.planet.Id, rt.Ui.DebugMapSelectedId);
            Assert.AreEqual(home, rt.State.planet.Id, "Guidance cannot teleport the player.");

            rt.Ui.DebugReset();
            rt.Ui.DebugMenu("debug");
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("service-diagnostics"));
            var testSuite = rt.Ui.DebugRoot.Q<Button>("debug-ad-test-suite");
            Assert.IsNotNull(testSuite, "Ad diagnostics must be discoverable even in the Editor.");
            Assert.IsFalse(testSuite.enabledSelf, "The Editor cannot show native iOS ads.");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label =>
                label.text == UiText.Get("service.ads.test-editor")));
            rt.Ui.DebugReset();
            rt.Ui.DebugMenu("leaderboard");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("leaderboard-enable"),
                "The dedicated leaderboard page must preserve explicit online-services opt-in.");
        }

        static int ActiveRippleCount()
        {
            int count = 0;
            foreach (var ripple in Resources.FindObjectsOfTypeAll<RippleAnim>())
                if (ripple != null && ripple.gameObject.activeInHierarchy) count++;
            return count;
        }

        [Test]
        public void AuthoredDatabase_LoadsFromResources()
        {
            var db = GameDatabase.Load();
            Assert.IsNotNull(db);
            Assert.IsTrue(db.UsesImportedEconomy, "validated economy should be the live default");
            Assert.AreSame(Resources.Load<GameDatabase>("Frontier/EconomyDatabase"), db.ContentSource);
            Assert.IsNotNull(db.startPlanet);
            Assert.Greater(db.planets.Length, 0);
            Assert.Greater(db.resources.Length, 0);
            Assert.IsNotNull(ModelLibrary.Instance, "the model library asset is missing from Resources/Frontier");
        }

        [UnityTest]
        public IEnumerator SurfaceViewShowsStructuresAndDebrisWithoutResourceObjectsOrMovingSlots()
        {
            new GameObject("SurfaceInteractionBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            yield return null;
            var skip = rt.Ui.DebugRoot.Q<Button>("intro-skip");
            if (skip != null)
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = skip; skip.SendEvent(submit); }
            for (int i = 0; i < 240 && rt.Ui.DebugBusy; i++) yield return null;
            Assert.IsFalse(rt.Ui.DebugBusy);
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            rt.Ui.DebugReset();
            yield return null;
            var lumber = rt.State.StructureOfKind(rt.State.planet, StructureKind.Lumber);
            var structureAnchor = rt.Planet.Spin.Find("Struct_" + lumber.def.id);
            Assert.IsNotNull(structureAnchor);
            Vector3 anchor = structureAnchor.localPosition;
            var visualRoot = structureAnchor.Find("StructureVisualRoot");
            Assert.AreEqual(-0.045f, visualRoot.localPosition.y, 0.0001f, "Do not move the building.");
            var model = visualRoot.GetChild(0);
            Assert.AreEqual(0f, model.localPosition.y, 0.001f, "Foundation depth must not lift the model.");
            var mesh = model.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(-0.36f, mesh.bounds.min.y, 0.0001f, "The extra foundation extends below its original origin.");
            Vector3 overview = rt.Camera.transform.position;
            rt.State.DismissFirstSessionGuide();
            rt.State.Notify();
            yield return null;
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("world-view-toggle"), "Zoom gestures replace the camera toggle.");
            rt.Ui.DebugWorldZoom(1f);
            yield return null;
            yield return null;
            Assert.IsTrue(rt.Planet.CloseView);
            Assert.Greater(Mathf.Abs(rt.Camera.transform.position.z), Mathf.Abs(overview.z) * 0.5f,
                "Entering surface view must animate instead of snapping to the destination.");
            yield return new WaitForSecondsRealtime(0.7f);
            Assert.Less(Mathf.Abs(rt.Camera.transform.position.z), Mathf.Abs(overview.z) * 0.5f);
            Assert.AreEqual(anchor, structureAnchor.localPosition, "Saved building slots must not move when resource visuals are removed.");
            foreach (var t in rt.Planet.Spin.GetComponentsInChildren<Transform>(true))
            {
                Assert.IsFalse(t.name.StartsWith("Gather_", StringComparison.Ordinal));
                Assert.AreNotEqual("ResourceSeam", t.name);
            }
            var resource = rt.State.planet.SpotsFor(MinigameKind.Chop)[0].resource;
            Assert.IsTrue(rt.Surface.SimulateTap(lumber));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == resource.LocalizedName));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("harvest-start-" + resource.id + "-" + MinigameKind.Chop));
            rt.Ui.DebugReset();
            rt.Ui.DebugWorldZoom(-1f);
            yield return null;
            yield return null;
            Assert.IsFalse(rt.Planet.CloseView);
            yield return WaitForCamera(rt.Camera, overview);
            rt.Ui.DebugWorldZoom(1f);
            yield return new WaitForSecondsRealtime(0.15f);
            Vector3 midTransition = rt.Camera.transform.position;
            Assert.AreNotEqual(overview, midTransition);
            rt.Ui.DebugWorldZoom(-1f);
            yield return null;
            Assert.Less(Vector3.Distance(midTransition, rt.Camera.transform.position),
                Vector3.Distance(midTransition, overview) * 0.5f,
                "Reversing the camera mid-flight must start from its current position.");
            yield return WaitForCamera(rt.Camera, overview);

            rt.State.backpack.Set(resource.id, 0);
            bool found = false;
            var costs = UiKit.CostRow(new List<ItemAmount> { new ItemAmount { resource = resource, amount = 1 } },
                rt.State, true, r => found = r == resource);
            costs.style.position = Position.Absolute;
            costs.style.left = 200;
            costs.style.top = 300;
            rt.Ui.DebugRoot.Add(costs);
            yield return null;
            var find = costs.Q<Button>("find-resource-" + resource.id);
            Assert.IsNotNull(find);
            Assert.AreEqual(UiText.Get("resource.find", resource.LocalizedName), find.tooltip);
            Assert.IsTrue(find.focusable);
            Assert.IsEmpty(find.text, "the resource icon replaces the separate FIND label");
            Assert.IsNotNull(find.Q<Label>(), "The complete resource chip includes its balance inside the button.");
            Assert.IsTrue(find.ClassListContains("fr-itemchip"));
            Assert.IsNotNull(find.Q(className: "fr-icon"));
            Assert.IsTrue(find.ClassListContains("fr-itemchip-find"));
            Assert.IsFalse(find.ClassListContains("fr-resource-find-icon"));
            Assert.AreEqual(1, costs.Query<Button>().ToList().Count);
            Assert.AreSame(find, find.panel.Pick(find.Q<Label>().worldBound.center),
                "Tapping the balance must hit the same button as the resource icon.");
            Assert.AreEqual(0f, find.resolvedStyle.minHeight.value);
            float compactHeight = find.resolvedStyle.height;
            Assert.Greater(compactHeight, 0f);
            Assert.Less(compactHeight, UiKit.Size.Touch, "Costs retain their tighter chip size.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = find; find.SendEvent(submit); }
            Assert.IsTrue(found, "native keyboard activation must still find the resource");
            costs.RemoveFromHierarchy();
            rt.State.backpack.Set(resource.id, 1);
            var affordable = UiKit.CostRow(new List<ItemAmount> { new ItemAmount(resource, 1) },
                rt.State, true, _ => Assert.Fail("Owned resources must not expose a missing-item action."));
            Assert.IsNull(affordable.Q<Button>());
            affordable.style.position = Position.Absolute;
            affordable.style.left = 200;
            affordable.style.top = 300;
            rt.Ui.DebugRoot.Add(affordable);
            yield return null;
            Assert.That(affordable[0].resolvedStyle.height, Is.EqualTo(compactHeight).Within(1f / rt.Ui.DebugPanelScale),
                "Owned and missing resource chips must use the same height.");
            affordable.RemoveFromHierarchy();
            rt.Ui.DebugWorldZoom(1f);
            yield return null;
            Assert.IsTrue(rt.Planet.CloseView);
            Assert.IsTrue(rt.Defense.StartWave(1));
            yield return null;
            yield return null;
            Assert.IsFalse(rt.Planet.CloseView, "called waves need the full planet visible");
            yield return new WaitForSecondsRealtime(0.7f);
            Assert.AreEqual(overview, rt.Camera.transform.position);
        }

        [Test]
        public void RemovingResourceDirectionsPreservesEveryExistingSlotPrefix()
        {
            foreach (int count in new[] { 12, 18, 30 })
            {
                var existing = WorldSurface.SlotDirections(count + 9);
                var current = WorldSurface.SlotDirections(count);
                for (int slot = 0; slot < count; slot++) Assert.AreEqual(existing[slot], current[slot], "slot " + slot);
            }
        }

        [UnityTest]
        public IEnumerator BuildingHarvestAccessCollectsSurfaceScrapOnceAndRoutesPendingJobs()
        {
            new GameObject("HarvestListBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            yield return null;
            var skip = rt.Ui.DebugRoot.Q<Button>("intro-skip");
            if (skip != null)
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = skip; skip.SendEvent(submit); }
            for (int i = 0; i < 240 && rt.Ui.DebugBusy; i++) yield return null;
            Assert.IsFalse(rt.Ui.DebugBusy);
            var wood = rt.Db.FindResource("wood");
            var scrap = rt.Db.scrap;
            rt.State.backpack.Clear();
            rt.Ui.DebugShop(1);
            Assert.IsNull(rt.Ui.DebugRoot.Q("build-harvest"));
            Assert.IsNull(rt.Ui.DebugRoot.Q("build-jobs"));
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("harvest-start-" + wood.id + "-Chop"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shop-structure-" + rt.Db.StructureOfKind(StructureKind.Lumber).id));
            var lumber = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            var mine = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Mine), 1);
            Assert.IsNotNull(lumber); Assert.IsNotNull(mine);
            yield return null;
            rt.Ui.DebugReset();
            Assert.IsTrue(rt.Surface.SelectStructure(mine));
            var start = rt.Ui.DebugRoot.Q<Button>("harvest-start-" + scrap.id + "-Mine");
            Assert.IsNotNull(start, "Surface scrap remains harvestable by tapping the Mining Rig.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = start; start.SendEvent(submit); }
            Assert.IsTrue(rt.Ui.DebugBusy);
            Assert.IsInstanceOf<ConnectedMiningGame>(rt.Ui.DebugActiveGather);
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 1, 1);
            deadline = Time.realtimeSinceStartup + 5;
            while (rt.Ui.DebugRoot.Q<Button>("minigame-collect-resources") == null && Time.realtimeSinceStartup < deadline)
                yield return null;
            var collect = rt.Ui.DebugRoot.Q<Button>("minigame-collect-resources");
            Assert.IsNotNull(collect);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = collect; collect.SendEvent(submit); }
            int earned = rt.State.Count(scrap);
            Assert.Greater(earned, 0);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = collect; collect.SendEvent(submit); }
            Assert.AreEqual(earned, rt.State.Count(scrap));
            Assert.IsFalse(rt.Ui.DebugBusy);
            yield return null;

            Assert.IsTrue(rt.Surface.SimulateTap(lumber));
            start = rt.Ui.DebugRoot.Q<Button>("harvest-start-" + wood.id + "-Chop");
            Assert.IsNotNull(start);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = start; start.SendEvent(submit); }
            Assert.IsInstanceOf<DirectionalLumberGame>(rt.Ui.DebugActiveGather);
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 1, 1);
            deadline = Time.realtimeSinceStartup + 5;
            while (rt.Ui.DebugRoot.Q<Button>("minigame-collect-resources") == null && Time.realtimeSinceStartup < deadline)
                yield return null;
            collect = rt.Ui.DebugRoot.Q<Button>("minigame-collect-resources");
            Assert.IsNotNull(collect);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = collect; collect.SendEvent(submit); }
            Assert.Greater(rt.State.Count(wood), 0);

            mine = rt.State.StructureOfKind(rt.State.planet, StructureKind.Mine);
            rt.State.DebugSetBuilderJob(mine, 600, 2);
            yield return null;
            rt.Ui.DebugReset();
            Assert.IsTrue(rt.Surface.SelectStructure(mine));
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("harvest-start-" + scrap.id + "-Mine"));
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("structure-open-jobs"));
            var pending = rt.Ui.DebugRoot.Q<Button>("world-open-jobs");
            Assert.IsNotNull(pending, "Crews are available from the single HUD construction shortcut.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = pending; pending.SendEvent(submit); }
            Assert.IsFalse(rt.Ui.DebugBusy);
            Assert.AreEqual(earned, rt.State.Count(scrap));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("builder-jobs"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("builder-finish-" + mine.planetId + "-" + mine.slot));
        }

        static IEnumerator WaitForCamera(Camera camera, Vector3 target)
        {
            float deadline = Time.realtimeSinceStartup + 3f;
            while (!camera.transform.position.Equals(target) && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.AreEqual(target, camera.transform.position);
        }

        [UnityTest]
        public IEnumerator RankedAliensUseArmorHealthArcsAndOnlyDieOnce()
        {
            var state = new GameState(GameDatabase.Load(), false);
            var host = new GameObject("RankedAlienProbe");
            var defense = host.AddComponent<DefenseController>();
            defense.enabled = false;
            defense.Init(null, null, state);
            Assert.IsTrue(defense.StartWave(1));
            try
            {
                foreach (var rank in new[] { AlienRank.Elite, AlienRank.Boss })
                {
                    var data = Array.Find(state.db.enemies, e => e.rank == rank);
                    Assert.IsNotNull(data);
                    var alien = AlienActor.Spawn(data, defense.Current.healthMult, Vector3.right * 20f, defense);
                    float initial = alien.health;
                    var ring = alien.transform.Find(rank + "Health").GetComponent<LineRenderer>();
                    Assert.AreEqual(33, ring.positionCount);
                    alien.Damage(10f);
                    Assert.AreEqual(initial - data.DamageAfterArmor(10f), alien.health, 0.001f);
                    Assert.Less(ring.GetPosition(ring.positionCount - 1).y, ring.GetPosition(0).y);
                    int killed = defense.Killed;
                    alien.Damage(initial * 20f);
                    alien.Damage(initial * 20f);
                    Assert.AreEqual(killed + 1, defense.Killed);
                    Assert.IsFalse(AlienActor.All.Contains(alien));
                }
            }
            finally
            {
                defense.DebugEnd(false);
                Object.Destroy(host);
            }
            yield return null;
        }

        [Test]
        public void WaveVictoryAwardsUnlockingXpOnceAndDefeatAwardsNone()
        {
            var state = new GameState(GameDatabase.Load(), false);
            var host = new GameObject("WaveXpProbe");
            try
            {
                var defense = host.AddComponent<DefenseController>();
                defense.enabled = false;
                defense.Init(null, null, state);
                state.DebugSetLevel(1);
                int threshold = new Progression(() => FrontierSettings.I.xpPerLevelBase).XpForLevel(2);
                int reward = defense.Preview(1).xp;
                state.AddXp(Math.Max(0, threshold - reward));
                Assert.IsNotNull(state.PlayerLevelLockReason(2));
                int before = state.xp;
                Assert.IsTrue(defense.StartWave(1));
                defense.DebugEnd(false);
                Assert.AreEqual(before, state.xp, "Defeated waves must not pay victory XP.");
                Assert.IsNotNull(state.PlayerLevelLockReason(2));

                Assert.IsTrue(defense.StartWave(1));
                reward = defense.Current.xp;
                defense.DebugEnd(true);
                Assert.AreEqual(before + reward, state.xp);
                Assert.IsNull(state.PlayerLevelLockReason(2), "Winning waves must advance the same level used by purchase gates.");
                defense.DebugEnd(true);
                Assert.AreEqual(before + reward, state.xp, "A settled wave must not award XP again.");
                Assert.IsTrue(state.Save());
                var loaded = new GameState(state.db, true);
                Assert.AreEqual(state.xp, loaded.xp);
                Assert.IsNull(loaded.PlayerLevelLockReason(2));
            }
            finally { Object.Destroy(host); }
        }

        [UnityTest]
        public IEnumerator ResearchAndShipShowConciseXpAndKeepLearningInHowToPlay()
        {
            new GameObject("XpProgressionBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Ui.DebugResearch();
            yield return null;
            var progress = rt.Ui.DebugRoot.Q("player-xp-progression");
            Assert.IsNotNull(progress);
            Assert.IsTrue(progress.Query<Label>().ToList().Exists(l => l.text == UiText.Get("progression.xp-status",
                rt.State.PlayerLevel, rt.State.XpToNextLevel, rt.State.PlayerLevel + 1)));
            Assert.IsFalse(progress.Query<Label>().ToList().Exists(l => l.text == UiText.Get("progression.xp-help")));
            var waves = rt.Ui.DebugRoot.Q<Button>("progression-open-waves");
            Assert.IsNull(waves, "Research should not repeat a full-row XP tutorial action.");
            rt.Ui.DebugShip(1);
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("progression-open-waves"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("player-xp-progression"));
            rt.Ui.DebugMenu("ranks");
            Assert.IsNull(rt.Ui.DebugRoot.Q("era-progress"));
            rt.Ui.DebugMenu("tutorial");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("era-progress"));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("tutorial.defend.body")));
            rt.Ui.DebugFirstSessionGuide(0);
            var help = rt.Ui.DebugRoot.Q<Button>("first-session-guide-help");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = help; help.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("era-progress"));
        }

        [Test]
        public void WavePreviewAppliesModifiersAndKeepsBossRewardsDeterministic()
        {
            var state = new GameState(GameDatabase.Load(), false);
            var host = new GameObject("WavePreviewProbe");
            try
            {
                var defense = host.AddComponent<DefenseController>();
                defense.Init(null, null, state);
                for (int wave = 1; wave < 10; wave++) state.WaveCleared(state.planet);
                var info = defense.Preview(1);
                var repeat = defense.Preview(1);
                Assert.AreEqual(10, info.waveNumber);
                Assert.IsNotNull(info.modifier);
                Assert.AreEqual(state.db.formula.HealthMult(10) * info.modifier.health, info.healthMult, 0.001f);
                Assert.AreEqual(info.modifier.damage, info.damageMult, 0.001f);
                Assert.AreEqual(info.modifier.speed, info.speedMult, 0.001f);
                Assert.AreEqual(1, info.aliens.FindAll(e => e.rank == AlienRank.Boss).Count);
                var expected = new Dictionary<ResourceSO, float>();
                foreach (var alien in info.aliens)
                    foreach (var item in alien.bounty)
                    {
                        expected.TryGetValue(item.resource, out float value);
                        expected[item.resource] = value + item.amount * info.rewardMult;
                    }
                Assert.AreEqual(expected.Count, info.reward.Count);
                for (int i = 0; i < info.reward.Count; i++)
                {
                    var item = info.reward[i];
                    Assert.AreEqual(Mathf.Max(1, Mathf.RoundToInt(expected[item.resource])), item.amount);
                    Assert.AreSame(item.resource, repeat.reward[i].resource);
                    Assert.AreEqual(item.amount, repeat.reward[i].amount);
                }
            }
            finally { Object.Destroy(host); }
        }

        [Test]
        public void GameState_StartsAndSavesInAnIsolatedFolder()
        {
            var state = new GameState(GameDatabase.Load(), false);
            state.AddXp(10);
            Assert.AreEqual(10, state.xp);
            string file = Path.Combine(saveDir, "frontier_save.json");
            Assert.IsFalse(File.Exists(file), "changes only mark the state dirty; the write is debounced");
            Assert.IsTrue(state.Flush(), "Flush writes the pending changes");
            Assert.IsTrue(File.Exists(file), "the save must go to the override folder");
        }

        [UnityTest]
        public IEnumerator SurfaceLabelsUseSharedWorldToolkitAndRespectVisibility()
        {
            new GameObject("WorldLabelBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Ui.enabled = false;
            rt.Planet.Show(rt.State.planet, false, rt.State.TerraformerStageOn(rt.State.planet));
            var first = rt.State.DebugPlace(rt.State.db.FindStructure("warehouse"), 0);
            rt.State.DebugPlace(rt.State.db.FindStructure("gunner"), 1);
            rt.Planet.Frozen = true;
            yield return null;
            var anchor = rt.Planet.Spin.Find("Struct_warehouse");
            var label = anchor.Find("Label").GetComponent<UIDocument>();
            var other = rt.Planet.Spin.Find("Struct_gunner/Label").GetComponent<UIDocument>();
            Assert.IsNotNull(label);
            Assert.IsNull(anchor.GetComponentInChildren<TextMesh>());
            Assert.AreEqual(PanelRenderMode.WorldSpace, label.panelSettings.renderMode);
            Assert.AreSame(label.panelSettings, other.panelSettings, "World labels must not create a panel per structure.");
            Assert.AreNotSame(rt.Document.panelSettings, label.panelSettings);
            var previousPreset = PresentationQuality.Preset;
            try
            {
                PresentationQuality.Preset = QualityPreset.Low;
                Assert.AreEqual(1024, label.panelSettings.dynamicAtlasSettings.maxAtlasSize);
                Assert.AreEqual(1024, rt.Document.panelSettings.dynamicAtlasSettings.maxAtlasSize);
            }
            finally { PresentationQuality.Preset = previousPreset; }
            Assert.AreEqual(PickingMode.Ignore, label.rootVisualElement.pickingMode);
            StringAssert.Contains("LV" + first.level, label.rootVisualElement.Q<Label>().text);
            Assert.AreEqual(340f, label.rootVisualElement.resolvedStyle.width, 0.1f);
            rt.Surface.ShowStructureLabels = false;
            yield return null;
            Assert.AreEqual(Visibility.Hidden, label.rootVisualElement.resolvedStyle.visibility);
            rt.Surface.Selected = anchor;
            rt.Camera.GetComponent<CameraFit>().enabled = false;
            rt.Camera.transform.position = anchor.position + (anchor.position - rt.Planet.Spin.position).normalized * 10f;
            rt.Camera.transform.LookAt(rt.Planet.Spin.position);
            yield return null;
            yield return null;
            Assert.IsTrue(rt.Surface.Visible(anchor.TransformPoint(Vector3.up * 0.3f)));
            Assert.AreEqual(Visibility.Visible, label.rootVisualElement.resolvedStyle.visibility);
            rt.Surface.Locked = true;
            yield return null;
            yield return null;
            Assert.AreEqual(Visibility.Hidden, label.rootVisualElement.resolvedStyle.visibility);
            rt.Surface.Locked = false;
            rt.Surface.BuildMode = true;
            yield return null;
            var pads = rt.Planet.Spin.GetComponentsInChildren<UIDocument>();
            Assert.Greater(pads.Length, 2);
            foreach (var document in pads) Assert.AreSame(label.panelSettings, document.panelSettings);
            rt.Surface.BuildMode = false;
            yield return null;
            Assert.AreEqual(2, rt.Planet.Spin.GetComponentsInChildren<UIDocument>().Length);
        }

        [UnityTest]
        public IEnumerator StructureMomentsPreserveUnchangedModelsAndDoNotReplayOnArrival()
        {
            new GameObject("StructureMomentsBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var state = rt.State;
            var first = state.DebugPlace(state.db.FindStructure("warehouse"), 0);
            Assert.IsNotNull(first);
            var anchor = rt.Planet.Spin.Find("Struct_warehouse");
            Assert.IsNotNull(anchor);
            yield return null;
            Assert.Less(anchor.Find("StructureVisualRoot").localScale.x, 1f);
            Assert.AreEqual(Vector3.down * 0.045f, anchor.Find("StructureVisualRoot").localPosition);
            state.DebugPlace(state.db.FindStructure("gunner"), 1);
            Assert.AreSame(anchor, rt.Planet.Spin.Find("Struct_warehouse"), "Unrelated builds must not recreate or reanimate existing models.");
            first.record.buildEndUtc = UtcText.Format(DateTime.UtcNow.AddHours(1));
            state.Notify();
            yield return null;
            anchor = rt.Planet.Spin.Find("Struct_warehouse");
            Assert.IsNotNull(anchor.Find("ConstructionScan"));
            rt.Ui.DebugBuilders();
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == state.BuilderJobStatus(first)));
            Assert.IsFalse(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("command.maxed")),
                "A busy low-level structure must not be described as maxed.");
            rt.Ui.DebugReset();
            Assert.IsTrue(rt.Surface.SimulateTap(first));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("structure.builder")));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == state.BuilderJobStatus(first)),
                "The tapped structure keeps its live job status.");
            rt.Ui.DebugReset();
            first.record.buildEndUtc = "";
            state.Notify();
            yield return null;
            anchor = rt.Planet.Spin.Find("Struct_warehouse");
            Assert.IsNull(anchor.Find("ConstructionScan"));
            Assert.Greater(anchor.Find("StructureVisualRoot").localScale.x, 1f, "Completion should pulse, not replay the small build-in.");
            yield return new WaitForSecondsRealtime(0.8f);
            Assert.Less(Vector3.Distance(Vector3.one, anchor.Find("StructureVisualRoot").localScale), 0.01f);
            var home = state.planet;
            rt.Planet.Show(home, false, state.TerraformerStageOn(home));
            yield return null;
            Assert.AreEqual(Vector3.down * 0.045f,
                rt.Planet.Spin.Find("Struct_warehouse/StructureVisualRoot").localPosition,
                "Returning to the world keeps the small placement offset.");
            Assert.Less(Vector3.Distance(Vector3.one,
                rt.Planet.Spin.Find("Struct_warehouse/StructureVisualRoot").localScale), 0.01f,
                "Loading or revisiting a world must not replay construction effects.");
        }

        [UnityTest]
        public IEnumerator BackDismissesOnlyTheTopSurfaceAndPreservesHarvestProgress()
        {
            new GameObject("BackNavigationBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            yield return null;
            rt.Ui.DebugMenu("settings");
            var language = rt.Ui.DebugRoot.Q<DropdownField>("settings-language");
            Assert.IsNotNull(language);
            Assert.AreEqual(UnityEngine.Localization.Settings.LocalizationSettings.AvailableLocales.Locales.Count,
                language.choices.Count);
            Assert.IsFalse(language.enabledSelf, "Only authored English is shipped; do not advertise unshipped translations.");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("settings-haptics"));
            var notifications = rt.Ui.DebugRoot.Q<Button>("settings-notifications");
            Assert.IsNotNull(notifications);
            Assert.IsFalse(notifications.enabledSelf, "Native notifications stay unavailable in the editor.");
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("settings-haptics"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q(className: "fr-modal"));
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsNull(rt.Ui.DebugRoot.Q(className: "fr-modal"));
            Assert.IsFalse(rt.Ui.HandleBack(), "Back at the world must not silently quit.");
            rt.Ui.DebugPack(-1);
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsNull(rt.Ui.DebugRoot.Q(className: "fr-modal"));
            rt.Ui.DebugMap(rt.State.planet, 2f);
            Assert.IsTrue(rt.Ui.HandleBack());
            yield return new WaitForSecondsRealtime(0.8f);
            Assert.IsFalse(rt.Ui.DebugMapOpen);
            Assert.IsFalse(rt.Ui.HandleBack());
            Assert.IsTrue(rt.Ui.DebugPausedGather(MinigameKind.Chop, true));
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("minigame-confirm-abandon"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("minigame-resume"));
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsNull(rt.Ui.DebugRoot.Q("minigame-pause-layer"));
            Assert.IsTrue(rt.Ui.DebugBusy);
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("minigame-resume"));
            rt.Ui.DebugReset();
        }

        sealed class LanguageTableProvider : UnityEngine.Localization.Settings.ITableProvider
        {
            public UnityEngine.Localization.Tables.StringTable complete, incomplete;

            public UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<TTable> ProvideTableAsync<TTable>(
                string tableCollectionName, UnityEngine.Localization.Locale locale)
                where TTable : UnityEngine.Localization.Tables.LocalizationTable
            {
                if (tableCollectionName != UiText.CollectionName) return default;
                var selected = locale.Identifier.Code == "fr" ? complete
                    : locale.Identifier.Code == "de" ? incomplete : null;
                return selected == null ? default
                    : UnityEngine.AddressableAssets.Addressables.ResourceManager.CreateCompletedOperation(selected as TTable, null);
            }
        }

        [UnityTest]
        public IEnumerator LanguageSelectionRefreshesLiveUiAndPersistsWithoutChangingProgress()
        {
            new GameObject("LanguageBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime);
            runtime.State.DebugPlace(runtime.State.db.FindStructure("warehouse"), 0);
            yield return null;
            var database = UnityEngine.Localization.Settings.LocalizationSettings.StringDatabase;
            var locales = UnityEngine.Localization.Settings.LocalizationSettings.AvailableLocales;
            var previousProvider = database.TableProvider;
            var previousLocale = UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale;
            bool hadPreference = PlayerPrefs.HasKey(UiText.LocalePreferenceKey);
            string preference = PlayerPrefs.GetString(UiText.LocalePreferenceKey, "");
            var french = UnityEngine.Localization.Locale.CreateLocale("fr");
            var german = UnityEngine.Localization.Locale.CreateLocale("de");
            var complete = ScriptableObject.CreateInstance<UnityEngine.Localization.Tables.StringTable>();
            var incomplete = ScriptableObject.CreateInstance<UnityEngine.Localization.Tables.StringTable>();
            var source = Resources.Load<UiStringTableSO>("Frontier/UiStrings");
            complete.SharedData = ScriptableObject.CreateInstance<UnityEngine.Localization.Tables.SharedTableData>();
            incomplete.SharedData = ScriptableObject.CreateInstance<UnityEngine.Localization.Tables.SharedTableData>();
            complete.SharedData.TableCollectionName = incomplete.SharedData.TableCollectionName = UiText.CollectionName;
            complete.LocaleIdentifier = french.Identifier;
            incomplete.LocaleIdentifier = german.Identifier;
            foreach (var entry in source.entries) complete.AddEntry(entry.key, entry.text);
            foreach (var entry in source.entries)
                if (entry.key.StartsWith("content.", StringComparison.Ordinal))
                    complete.GetEntry(entry.key).Value = "LOCALIZED " + entry.key;
            foreach (var entry in source.entries)
                if (entry.key.StartsWith("planet.blurb.opener.", StringComparison.Ordinal)
                    || entry.key.StartsWith("planet.blurb.belt.", StringComparison.Ordinal))
                    complete.GetEntry(entry.key).Value = "LOCALIZED TERRAIN";
            complete.GetEntry("planet.enum.biome.lush").Value = "LOCALIZED BIOME";
            complete.GetEntry("nav.command").Value = "LOCALIZED RESEARCH";
            complete.GetEntry("nav.menu").Value = "LOCALIZED MENU";
            complete.GetEntry("settings.language").Value = "LOCALIZED LANGUAGE";
            complete.GetEntry("guide.skip").Value = "LOCALIZED SKIP";
            complete.GetEntry("service.deletion.partial").Value = "LOCALIZED PARTIAL {0}";
            complete.GetEntry("service.cloud.conflict").Value = "LOCALIZED CONFLICT";
            complete.GetEntry("service.notifications.denied").Value = "LOCALIZED NOTIFICATIONS";
            foreach (var entry in source.entries)
                if (entry.key.StartsWith("settings.quality-preset.", StringComparison.Ordinal))
                    complete.GetEntry(entry.key).Value = "LOCALIZED QUALITY";
            var provider = new LanguageTableProvider { complete = complete, incomplete = incomplete };
            locales.AddLocale(french);
            locales.AddLocale(german);
            database.TableProvider = provider;
            int structures = runtime.State.structures.Count, shards = runtime.State.ShardBalance;
            string planet = runtime.State.planet.Id;
            var contentDb = runtime.State.db;
            string catalogEnglish = JsonUtility.ToJson(contentDb.ToCatalog());
            var existingStructure = runtime.State.structures[0].def;
            string structureEnglish = existingStructure.displayName;
            var research = contentDb.research[0];
            var ladder = contentDb.toolLadders[0];
            var objective = runtime.State.Objectives[0];
            var generated = runtime.State.universe.FindGenerated(Frontier.Universe.Biome.Lush, null);
            string generatedEnglish = generated.Description;
            ulong generatedSeed = generated.Seed;
            string notificationError = NotificationPreferences.LastError;
            try
            {
                var partialDeletion = ServiceMessage.Get("service.deletion.partial",
                    ServiceMessage.Get("service.cloud.conflict"));
                runtime.Ui.GetType().GetField("accountDeletionFailure",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .SetValue(runtime.Ui, partialDeletion);
                NotificationPreferences.ReportFailure(ServiceMessage.Get("service.notifications.denied"));
                runtime.Ui.DebugMenu("settings");
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == partialDeletion.ToString()));
                var dropdown = runtime.Ui.DebugRoot.Q<DropdownField>("settings-language");
                Assert.IsTrue(dropdown.enabledSelf);
                dropdown.value = french.LocaleName;
                string overlapping = null;
                yield return UiText.SelectLocale("en", message => overlapping = message);
                Assert.AreEqual(UiText.Get("settings.language.busy"), overlapping);
                deadline = Time.realtimeSinceStartup + 10f;
                while (UiText.IsChangingLocale && Time.realtimeSinceStartup < deadline) yield return null;
                yield return null;
                Assert.AreEqual("fr", UiText.LocaleCode);
                Assert.AreEqual("fr", PlayerPrefs.GetString(UiText.LocalePreferenceKey));
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == "LOCALIZED RESEARCH"));
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == "LOCALIZED MENU"));
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == "LOCALIZED LANGUAGE"));
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                    .Exists(label => label.text == "LOCALIZED PARTIAL LOCALIZED CONFLICT"));
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                    .Exists(label => label.text != null && label.text.Contains("LOCALIZED NOTIFICATIONS")));
                Assert.IsTrue(runtime.Ui.DebugRoot.Q("settings-quality").Query<Label>().ToList()
                    .Exists(label => label.text == "QUALITY: LOCALIZED QUALITY"));
                Assert.AreEqual("LOCALIZED SKIP", runtime.Ui.DebugRoot.Q("first-session-guide-skip").tooltip);
                StringAssert.Contains("LOCALIZED TERRAIN", generated.Description);
                Assert.AreEqual("LOCALIZED BIOME", generated.BiomeName);
                Assert.AreEqual(generatedSeed, generated.Seed, "Language must not regenerate the planet.");
                Assert.IsTrue(runtime.Ui.DebugRoot.enabledSelf);
                foreach (var resource in contentDb.resources)
                    Assert.AreEqual("LOCALIZED content.resource." + resource.id + ".name", resource.LocalizedName);
                Assert.AreEqual("LOCALIZED content.structure." + existingStructure.id + ".name", existingStructure.LocalizedName);
                Assert.AreEqual("LOCALIZED content.research." + research.data.id + ".name", research.LocalizedName);
                Assert.AreEqual("LOCALIZED content.tool." + ladder.data.id + ".tier-" + ladder.data.tiers[0].tier,
                    ladder.TierName(ladder.data.tiers[0]));
                Assert.AreEqual("LOCALIZED content.objective." + objective.id + ".title", objective.LocalizedTitle);
                var modifier = contentDb.formula.modifiers[0];
                Assert.AreEqual("LOCALIZED content.wave-modifier.0.name", contentDb.formula.ModifierName(modifier));
                Assert.AreEqual(structureEnglish, existingStructure.displayName, "Translations must not rewrite authored fields.");
                Assert.AreEqual(catalogEnglish, JsonUtility.ToJson(contentDb.ToCatalog()), "Localization must not change gameplay catalog data.");
                var captions = runtime.Planet.Spin.GetComponentsInChildren<UIDocument>();
                Assert.IsTrue(Array.Exists(captions, caption => caption.rootVisualElement.Query<Label>().ToList()
                    .Exists(label => label.text != null && label.text.Contains(existingStructure.LocalizedName.ToUpper()))));
                runtime.Ui.DebugResearch();
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                    .Exists(label => label.text == research.LocalizedName.ToUpper()));
                runtime.Ui.DebugShip(1);
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                    .Exists(label => label.text == ladder.LocalizedName.ToUpper()));
                runtime.Ui.DebugMenu("goals");
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == objective.LocalizedTitle));
                runtime.Ui.DebugMenu("tutorial");
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text ==
                    "YOUR FRONTIER: LOCALIZED CONTENT.ERA." + runtime.State.Era.ToString().ToUpperInvariant() + ".NAME"));
                foreach (var requirement in Frontier.Economy.EraRules.NextRequirements(runtime.State.Era, runtime.State.EraProgress))
                    Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text ==
                        "LOCALIZED content.era-requirement." + requirement.Id + ".label"));

                string failure = null;
                LogAssert.Expect(LogType.Warning, "Frontier UI localization is missing a plain-text entry: " + source.entries[0].key);
                yield return UiText.SelectLocale("de", message => failure = message);
                Assert.AreEqual(UiText.Get("settings.language.failed"), failure);
                Assert.AreEqual("fr", UiText.LocaleCode);
                Assert.AreEqual(french, UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale);
                Assert.AreEqual("fr", PlayerPrefs.GetString(UiText.LocalePreferenceKey));
                yield return UiText.SelectLocale("not-installed", message => failure = message);
                Assert.AreEqual(UiText.Get("settings.language.unavailable"), failure);
                Assert.AreEqual("fr", UiText.LocaleCode);

                UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale = previousLocale;
                yield return UiText.InitializeLocalization();
                Assert.AreEqual("fr", UiText.LocaleCode, "Startup must honor the saved language, not the device locale.");
                Assert.AreEqual(structures, runtime.State.structures.Count);
                Assert.AreEqual(shards, runtime.State.ShardBalance);
                Assert.AreEqual(planet, runtime.State.planet.Id);
                yield return UiText.SelectLocale("en", message => Assert.IsNull(message));
                Assert.AreEqual(generatedEnglish, generated.Description);
                Assert.AreEqual(structureEnglish, existingStructure.LocalizedName);
                Assert.AreEqual(catalogEnglish, JsonUtility.ToJson(contentDb.ToCatalog()));
                runtime.Ui.DebugMenu("settings");
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == partialDeletion.ToString()));
                Assert.AreEqual(ServiceMessage.Get("service.notifications.denied").ToString(), NotificationPreferences.LastError);
            }
            finally
            {
                NotificationPreferences.LastError = notificationError;
                database.TableProvider = previousProvider;
                UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale = previousLocale;
                database.ReleaseTable(UiText.CollectionName, french);
                database.ReleaseTable(UiText.CollectionName, german);
                locales.RemoveLocale(french);
                locales.RemoveLocale(german);
                if (hadPreference) PlayerPrefs.SetString(UiText.LocalePreferenceKey, preference);
                else PlayerPrefs.DeleteKey(UiText.LocalePreferenceKey);
                PlayerPrefs.Save();
                Object.Destroy(complete.SharedData);
                Object.Destroy(incomplete.SharedData);
                Object.Destroy(complete);
                Object.Destroy(incomplete);
                Object.Destroy(french);
                Object.Destroy(german);
            }
        }

        [UnityTest]
        public IEnumerator SettingsResetProtectsPurchaseHistoryAndExplainsWhyItWasRefused()
        {
            new GameObject("PurchaseResetBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var grants = (IPurchaseGrantStore)rt.State;
            Assert.IsTrue(grants.CommitVerifiedPurchase(grants.ContextId,
                new VerifiedPurchase("test-only-store", "shards_1", "test-only-transaction")).succeeded);
            string context = grants.ContextId;
            int balance = rt.State.ShardBalance;
            string saved = File.ReadAllText(rt.State.saves.Store.PrimaryPath);
            rt.Ui.DebugMenu("settings");
            for (int press = 0; press < 2; press++)
            {
                var reset = rt.Ui.DebugRoot.Q<Button>("settings-reset");
                Assert.IsNotNull(reset);
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = reset;
                    reset.SendEvent(submit);
                }
                yield return null;
            }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("settings-reset"), "Settings must stay open after refusal.");
            Assert.AreEqual(context, grants.ContextId);
            Assert.AreEqual(balance, rt.State.ShardBalance);
            Assert.AreEqual(saved, File.ReadAllText(rt.State.saves.Store.PrimaryPath));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("purchase.recovery-required")));
        }

        [UnityTest]
        public IEnumerator SoundscapeTracksLiveDefenseAndMuteWithoutExtraSources()
        {
            bool wasMuted = Sfx.Muted;
            try
            {
                Sfx.Muted = false;
                new GameObject("SoundscapeBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                Assert.IsNotNull(Object.FindFirstObjectByType<FrontierSoundscape>());
                var library = Resources.Load<SoundscapeLibrary>("Frontier/SoundscapeLibrary");
                var sources = rt.Camera.GetComponents<AudioSource>();
                Assert.AreEqual(AudioService.VoiceCount + 2, sources.Length);
                var music = sources[AudioService.VoiceCount + 1];
                Assert.AreSame(library.exploration, music.clip);
                if (rt.State.backpack.Count(rt.Db.fuel.id) < 1) rt.State.Add(rt.Db.fuel, 1, false);
                Assert.IsTrue(rt.Defense.StartWave(1));
                deadline = Time.realtimeSinceStartup + 3;
                while (music.clip != library.combat && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreSame(library.combat, music.clip);
                Sfx.Muted = true;
                yield return null;
                Assert.IsFalse(music.isPlaying);
                Sfx.Muted = false;
                yield return null;
                Assert.AreSame(library.combat, music.clip);
                Assert.IsTrue(music.isPlaying);
                rt.Defense.DebugEnd(false);
                deadline = Time.realtimeSinceStartup + 3;
                while (music.clip != library.exploration && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreSame(library.exploration, music.clip);
                Assert.AreSame(library.Ambience(rt.State.planet.Weather), sources[AudioService.VoiceCount].clip);
            }
            finally { Sfx.Muted = wasMuted; }
        }

        [UnityTest]
        public IEnumerator Bootstrap_BuildsTheWholeSession()
        {
            var host = new GameObject("TestBootstrap");
            host.AddComponent<FrontierBootstrap>();

            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;

            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime, "FrontierBootstrap did not publish a FrontierRuntime within 30 s");
            Assert.IsNotNull(runtime.Db);
            Assert.IsTrue(UiText.UsesUnityLocalization, "Bootstrap must await the packaged Unity string table before building UI.");
            Assert.AreEqual("RESEARCH", UiText.Get("nav.command"));
            Assert.IsTrue(runtime.Db.UsesImportedEconomy);
            Assert.IsNotNull(runtime.State);
            Assert.IsInstanceOf<SessionClock>(runtime.State.clock,
                "The live session must anchor timer UTC to monotonic elapsed time.");
            Assert.IsNotNull(runtime.State.planet);
            Assert.IsNotNull(runtime.Camera);
            Assert.IsNotNull(runtime.Backdrop);
            Assert.IsNotNull(runtime.Planet);
            Assert.IsNotNull(runtime.Defense);
            Assert.IsNotNull(runtime.Surface);
            Assert.IsNotNull(runtime.Ui);
            Assert.IsNotNull(runtime.Document);
            Assert.AreSame(runtime.State.planet, runtime.Planet.Current, "the planet view must show the player's planet");
            Assert.IsNotNull(runtime.Camera.GetComponent<HarvestHaptics>(), "Harvest haptics must share the audio host lifecycle.");

            for (int i = 0; i < 10; i++) yield return null;
            Assert.IsNotNull(runtime.Document.rootVisualElement, "the UI document has no visual tree");
            Assert.Greater(runtime.Document.rootVisualElement.childCount, 0, "the UI was not built");
            runtime.Ui.DebugMenu("settings");
            var haptics = runtime.Ui.DebugRoot.Q<Button>("settings-haptics");
            Assert.IsNotNull(haptics);
            Assert.IsFalse(haptics.enabledSelf, "The editor must not claim native vibration support.");
            runtime.Ui.DebugReset();
            runtime.Ui.DebugMenu("ranks");
            Assert.IsNull(runtime.Ui.DebugRoot.Q("era-progress"));
            Assert.AreEqual(Frontier.Economy.FrontierEra.Landfall, runtime.State.Era);
            foreach (var key in new[] { "ranks.score", "ranks.record", "ranks.era-label" })
                Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get(key)), key);
            Assert.IsFalse(runtime.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("ranks.enable")),
                "Local Records must not contain online leaderboard controls.");
            runtime.Ui.DebugMenu("leaderboard");
            Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("ranks.enable")),
                "Online consent belongs on the separate Leaderboard page.");
            runtime.Ui.DebugMenu("shards");
            Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label =>
                label.text == UiText.Get("shards.balance", runtime.State.ShardBalance.ToString("N0"))));
            Assert.IsNotNull(runtime.Ui.DebugRoot.Query<Label>().ToList()
                .Find(label => label.text == UiText.Get("shards.ad.title")));
            Assert.IsNotNull(runtime.Ui.DebugRoot.Q<Button>("shards-watch-ad"),
                "Offers remain visible even when native playback is unavailable.");
            Assert.IsTrue(runtime.Ui.DebugRoot.Q<Button>("shards-watch-ad").enabledInHierarchy,
                "Editor offers use the timed development preview.");
            runtime.Ui.DebugMenu("ranks");
            runtime.Ui.DebugMenu("ranks");
            var score = runtime.State.FrontierScore;
            foreach (var pair in new Dictionary<string, string>
            {
                { "ranks.total", score.total.ToString("N0") }, { "ranks.reach", score.reach.ToString("N0") },
                { "ranks.worlds", score.worlds.ToString("N0") }, { "ranks.industry", score.industry.ToString("N0") },
                { "ranks.technology", score.tech.ToString("N0") }, { "ranks.defense", score.defense.ToString("N0") },
                { "ranks.atlas", score.atlas.ToString("N0") }
            })
            {
                var row = runtime.Ui.DebugRoot.Query<FrontierStatRow>().ToList()
                    .Find(candidate => candidate.Caption == UiText.Get(pair.Key));
                Assert.IsNotNull(row, pair.Key);
                Assert.AreEqual(pair.Value, row.Value, pair.Key);
            }
            runtime.Ui.DebugMenu("tutorial");
            var eraAction = runtime.Ui.DebugRoot.Q<Button>("era-next-action");
            Assert.IsNotNull(eraAction);
            Assert.IsTrue(eraAction.Query<Label>().ToList().Exists(label => label.text == UiText.Get("guide.action.map")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = eraAction; eraAction.SendEvent(submit); }
            Assert.IsNotNull(runtime.Ui.DebugRoot.Q(className: "fr-map"), "The next-era action should open the live map.");
            float discoveryDeadline = Time.realtimeSinceStartup + 5f;
            while (!runtime.State.IsMapDiscovered(runtime.State.planet.Star.Id) && Time.realtimeSinceStartup < discoveryDeadline)
                yield return null;
            Assert.IsTrue(runtime.State.IsMapDiscovered(runtime.State.planet.Star.Id),
                "Opening the map should persist the surveyed home system.");
            var pinToggle = runtime.Ui.DebugRoot.Q<Toggle>("map-pin-toggle");
            Assert.IsNotNull(pinToggle, "The selected destination should offer a map pin action.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = pinToggle; pinToggle.SendEvent(submit); }
            Assert.IsTrue(runtime.State.IsMapPinned(runtime.State.planet.Id));
            Assert.IsNotNull(runtime.Ui.DebugRoot.Q<Button>("map-pin-" + runtime.State.planet.Id),
                "Pinned destinations should be listed in the map card.");
            if (runtime.State.backpack.Count(runtime.Db.fuel.id) < 1)
                runtime.State.Add(runtime.Db.fuel, 1, false);
            int activeRipples = ActiveRippleCount();
            Vector3 planetCenter = runtime.Defense.Center;
            Assert.IsTrue(runtime.Defense.StartWave(1), "The bootstrap session should be able to start a test wave.");
            runtime.Defense.DebugEnd(false);
            Assert.Greater(ActiveRippleCount(), activeRipples,
                "Ending a called wave should emit a pooled result ripple on the current planet.");
            bool rippleAtPlanet = false;
            foreach (var ripple in Resources.FindObjectsOfTypeAll<RippleAnim>())
                if (ripple != null && ripple.gameObject.activeInHierarchy &&
                    (ripple.transform.position - planetCenter).sqrMagnitude < 0.0001f)
                    rippleAtPlanet = true;
            Assert.IsTrue(rippleAtPlanet, "The wave result effect must stay centered on the current planet.");
            runtime.Ui.DebugReset();
        }

        // Any Debug.LogError or exception during the frames below fails the test (Unity's default), so this also proves the UI
        // refresh handlers survive a state change.
        [UnityTest]
        public IEnumerator Ascension_RequiresConfirmation_ThenUpdatesTheLiveUniverseViewsAndRankEffects()
        {
            ascensionTestRules = Resources.Load<AscensionRulesSO>("Frontier/AscensionRules");
            previousAscensionEnabled = ascensionTestRules.enableAscension;
            ascensionTestRules.enableAscension = true;
            var seedState = new GameState(GameDatabase.Load(), false);
            seedState.DebugPlace(seedState.db.StructureOfKind(StructureKind.Terraformer), 0, 3);
            seedState.Save();
            string file = Path.Combine(saveDir, SaveSchema.FileName);
            var save = JsonUtility.FromJson<SaveV2>(File.ReadAllText(file));
            save.player.researched.Add("ascension_protocol");
            File.WriteAllText(file, JsonUtility.ToJson(save));
            new GameObject("AscensionTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime);
            for (int i = 0; i < 10; i++) yield return null;
            ulong originalSeed = runtime.State.universe.Seed;
            runtime.Ui.DebugMenu("ascension");
            Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("ascension.title", 0)));
            Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("ascension.summary")));
            Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("ascension.next-yield",
                    runtime.State.NextLegacyHarvestMultiplier, runtime.State.MaximumLegacyHarvestBonus * 100)));
            Assert.AreEqual(WhiteSpace.Normal, runtime.Ui.DebugRoot.Q<Label>("ascension-keeps").style.whiteSpace.value,
                "The retained/reset disclosure must wrap instead of clipping.");
            var review = runtime.Ui.DebugRoot.Q<Button>("ascension-review");
            Assert.IsNotNull(review);
            Assert.IsTrue(review.Query<Label>().ToList().Exists(label => label.text == UiText.Get("ascension.review")));
            Assert.IsNull(runtime.Ui.DebugRoot.Q<Button>("ascension-confirm"));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = review; review.SendEvent(submit); }
            var cancel = runtime.Ui.DebugRoot.Q<Button>("ascension-cancel");
            Assert.IsNotNull(cancel);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = cancel; cancel.SendEvent(submit); }
            Assert.AreEqual(0, runtime.State.AscensionRank);
            review = runtime.Ui.DebugRoot.Q<Button>("ascension-review");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = review; review.SendEvent(submit); }
            var confirm = runtime.Ui.DebugRoot.Q<Button>("ascension-confirm");
            Assert.IsNotNull(confirm);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = confirm; confirm.SendEvent(submit); }
            for (int i = 0; i < 5; i++) yield return null;
            Assert.AreEqual(1, runtime.State.AscensionRank);
            Assert.AreNotEqual(originalSeed, runtime.State.universe.Seed);
            Assert.AreSame(runtime.State.planet, runtime.Planet.Current);
            Assert.AreEqual(0, runtime.State.structures.Count);
            Assert.AreEqual(1, runtime.Planet.GetComponent<AscensionAura>().Rank);
            Assert.IsNotNull(runtime.Planet.Root.GetComponentInChildren<LineRenderer>());
            using (var travel = new Hyperspace.View.HyperspaceScene(runtime.Camera.transform, runtime.State.AscensionRank))
                Assert.AreEqual(AscensionStyle.Accent(1), travel.TrailColor);
            runtime.Ui.DebugReset();
            runtime.Ui.DebugMap(null, 2);
            for (int i = 0; i < 5; i++) yield return null;
            Assert.IsNotNull(runtime.Ui.DebugRoot.Q(className: "fr-map"));
            runtime.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator MenuTutorialAndShopUseAuthoredStringsWithoutChangingState()
        {
            new GameObject("StringScreenBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            int structures = rt.State.structures.Count, shards = rt.State.ShardBalance;
            rt.Ui.DebugMenu("");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("menu.tutorial")));
            rt.Ui.DebugMenu("tutorial");
            foreach (var step in new[] { "build", "storage", "gather", "refine", "defend", "travel", "upgrade" })
            {
                Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("tutorial." + step + ".title")));
                Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("tutorial." + step + ".body")));
            }
            rt.Ui.DebugMenu("about");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("about.body")));
            rt.Ui.DebugMenu("settings");
            foreach (var key in new[] { "privacy.title", "privacy.help", "recovery.title", "recovery.help" })
                Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get(key)), key);
            var consentChoices = rt.Ui.DebugRoot.Query<Button>(className: "fr-consent-choice").ToList();
            Assert.AreEqual(3, consentChoices.Count);
            foreach (var key in new[] { "privacy.analytics", "privacy.ads", "privacy.online" })
                Assert.IsTrue(consentChoices.Exists(choice => choice.Query<Label>().ToList()
                    .Exists(label => label.text == UiText.Get(key))), key);
            foreach (var choice in consentChoices)
            {
                var state = choice.Q<Label>(className: "fr-consent-choice-state");
                Assert.IsNotNull(state);
                Assert.IsTrue(state.text == UiText.Get("privacy.on") || state.text == UiText.Get("privacy.off"));
            }
            var assist = rt.Ui.DebugRoot.Q<Button>("assist-toggle");
            Assert.IsNull(assist, "travel settings must not expose an easy mode");
            rt.Ui.DebugResearch();
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("research.branch")));
            rt.Ui.DebugShip(1);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("tools.title")));
            Assert.AreEqual(1, rt.Ui.DebugRoot.Query<Label>().ToList().FindAll(label => label.text == UiText.Get("tools.mining")).Count);
            Assert.IsFalse(rt.Ui.DebugRoot.Query<Button>().ToList().Exists(button =>
                button.Query<Label>().ToList().Exists(label => label.text == "PICKAXE" || label.text == "DRILL")),
                "the legacy pick/drill tab bar must not survive above the shared upgrade list");
            rt.Ui.DebugReset();
            rt.Ui.DebugShop(0);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("shop.summary",
                rt.State.planet.Name, rt.State.FreePads(rt.State.planet), rt.State.planet.BuildingSlots,
                rt.State.BusyBuilderCount, rt.State.BuilderCount)));
            rt.Ui.DebugMenu("debug");
            var debugLabels = rt.Ui.DebugRoot.Query<Label>().ToList();
            foreach (var key in new[]
            {
                "debug.header", "debug.items", "debug.progress", "debug.generated-world", "debug.generated-help",
                "debug.biome.gas-giant", "debug.size.colossal", "debug.minimum-tier", "debug.dump-descriptor"
            })
                Assert.IsTrue(debugLabels.Exists(label => label.text == UiText.Get(key)), key);
            Assert.IsTrue(debugLabels.Exists(label => label.text == UiText.Get("debug.now-on", rt.State.planet.Name, rt.State.planet.Id)));
            Assert.AreEqual(structures, rt.State.structures.Count);
            Assert.AreEqual(shards, rt.State.ShardBalance);
            rt.Ui.DebugReset();
        }

        sealed class RanksFixture : IAuthService, ILeaderboardService
        {
            public bool IsConfigured { get { return true; } }
            public string CurrentPlayerId { get { return "rank-player"; } }
            public bool CanRecoverAccount { get { return false; } }
            public string RecoveryProviderName { get { return ""; } }
            public int signIns, submissions, reads;
            public string board;
            public long score;
            public TaskCompletionSource<ServiceResult<LeaderboardEntry>> pending;
            public Task<ServiceResult> InitializeAsync() { return Task.FromResult(ServiceResult.Success()); }
            public Task<ServiceResult<AuthIdentity>> SignInAnonymouslyAsync()
            {
                signIns++;
                return Task.FromResult(ServiceResult<AuthIdentity>.Success(new AuthIdentity(CurrentPlayerId, true)));
            }
            public Task<ServiceResult<AuthIdentity>> LinkRecoveryAccountAsync() { throw new InvalidOperationException(); }
            public Task<ServiceResult<AuthIdentity>> SignInWithRecoveryAccountAsync() { throw new InvalidOperationException(); }
            public Task<ServiceResult> DeleteAccountAsync(string id) { return Task.FromResult(ServiceResult.Success()); }
            public Task<ServiceResult<LeaderboardEntry>> SubmitScoreAsync(string boardId, long value)
            {
                submissions++;
                board = boardId;
                score = value;
                return pending != null ? pending.Task : Task.FromResult(ServiceResult<LeaderboardEntry>.Success(
                    new LeaderboardEntry(CurrentPlayerId, "", value, 27, true)));
            }
            public Task<ServiceResult<IReadOnlyList<LeaderboardEntry>>> GetScoresAsync(string boardId, int limit)
            {
                reads++;
                return Task.FromResult(ServiceResult<IReadOnlyList<LeaderboardEntry>>.Success(
                    new List<LeaderboardEntry> { new LeaderboardEntry("other", "", 9999, 1, true) }));
            }
        }

        [UnityTest]
        public IEnumerator OnlineLeaderboardOptInAndPageOpeningUploadTheActualScore()
        {
            new GameObject("RanksBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            yield return null;
            var consent = new ConsentService(new DeletionConsentStore());
            var provider = new RanksFixture();
            var unavailable = new UnavailableFrontierProvider();
            var services = new FrontierServices(consent, unavailable, unavailable, provider, provider,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable, "Lifetime_Earnings_Leaderboard");
            rt.Ui.DebugSetServices(services);
            rt.Ui.DebugMenu("");
            void Press(string name)
            {
                var button = rt.Ui.DebugRoot.Q<Button>(name);
                Assert.IsNotNull(button, name);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            }
            Assert.AreEqual(0, provider.signIns + provider.submissions + provider.reads);
            Press("menu-leaderboard");
            Assert.AreEqual(0, provider.signIns + provider.submissions + provider.reads,
                "Opening the page does not bypass online-services opt-in.");
            Press("leaderboard-enable");
            yield return null;
            Assert.IsTrue(consent.Current.onlineServicesAllowed);
            Assert.IsFalse(consent.Current.analyticsAllowed || consent.Current.adsAllowed);
            Assert.AreEqual(1, provider.signIns);
            Assert.AreEqual(1, provider.submissions);
            Assert.AreEqual(rt.State.FrontierScore.total, provider.score);
            Assert.AreEqual("Lifetime_Earnings_Leaderboard", provider.board);
            Assert.AreEqual(1, provider.reads);
            Assert.AreEqual(UiText.Get("ranks.your-rank", 27, provider.score.ToString("N0")),
                rt.Ui.DebugRoot.Q<Label>("leaderboard-player-rank").text);
            var podium = rt.Ui.DebugRoot.Q("leaderboard-podium");
            Assert.IsNotNull(podium, "The top three have a distinct podium.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("leaderboard-publish"), "Opening the page replaces manual posting.");
            Assert.IsTrue(podium.Query<Label>().ToList().Exists(l =>
                l.text == UiText.Get("service.leaderboard.unknown-pilot")));

            provider.pending = new TaskCompletionSource<ServiceResult<LeaderboardEntry>>();
            rt.Ui.DebugMenu("");
            Press("menu-leaderboard");
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("leaderboard-retry"), "Loading starts automatically and exposes no extra upload action.");
            Assert.AreEqual(2, provider.submissions);
            provider.pending.SetResult(ServiceResult<LeaderboardEntry>.Failed("Network unavailable"));
            yield return null;
            Assert.IsTrue(rt.Ui.DebugRoot.Q<Button>("leaderboard-retry").enabledSelf);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text.Contains("Network unavailable")));
            Assert.AreEqual(1, provider.reads, "A failed submission cannot claim a successful refresh.");
            provider.pending = null;
            Press("leaderboard-retry");
            yield return null;
            Assert.AreEqual(2, provider.reads);

            provider.pending = new TaskCompletionSource<ServiceResult<LeaderboardEntry>>();
            rt.Ui.DebugMenu("");
            Press("menu-leaderboard");
            consent.SavePreferences(false, false, false);
            consent.SavePreferences(false, false, true);
            provider.pending.SetResult(ServiceResult<LeaderboardEntry>.Success(
                new LeaderboardEntry("rank-player", "", provider.score, 27, true)));
            yield return null;
            Assert.AreEqual(2, provider.reads, "Withdrawal must prevent the next request, even after re-opt-in.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("leaderboard-player-rank"));
        }

        sealed class AnalyticsFixture : IAnalyticsService
        {
            public bool IsConfigured { get { return true; } }
            public int initializations;
            public bool allowed, initialized, collecting;
            public TaskCompletionSource<ServiceResult> pending;
            public void SetDataCollectionAllowed(bool value)
            {
                allowed = value;
                collecting = initialized && allowed;
            }
            public async Task<ServiceResult> InitializeAsync()
            {
                initializations++;
                var result = pending != null ? await pending.Task : ServiceResult.Success();
                initialized = result.succeeded;
                collecting = initialized && allowed;
                return result;
            }
            public ServiceResult RecordEvent(string name, IReadOnlyDictionary<string, string> parameters)
            {
                throw new InvalidOperationException("Activation must not emit custom gameplay events.");
            }
        }

        static FrontierServices AnalyticsServices(ConsentService consent, AnalyticsFixture provider)
        {
            var unavailable = new UnavailableFrontierProvider();
            return new FrontierServices(consent, unavailable, unavailable, unavailable, unavailable,
                unavailable, provider, unavailable, new LocalTimeService(), unavailable);
        }

        [UnityTest]
        public IEnumerator AnalyticsStartsOnlyAfterOptInAndWithdrawalDuringInitializationStopsCollection()
        {
            var consent = new ConsentService(new DeletionConsentStore());
            var provider = new AnalyticsFixture { pending = new TaskCompletionSource<ServiceResult>() };
            var app = new GameObject("AnalyticsLifecycle").AddComponent<FrontierApp>();
            app.Init(null, AnalyticsServices(consent, provider));
            yield return null;
            Assert.AreEqual(0, provider.initializations);
            Assert.IsFalse(provider.allowed);
            consent.SavePreferences(true, false, false);
            Assert.AreEqual(1, provider.initializations);
            Assert.IsFalse(consent.Current.onlineServicesAllowed);
            Assert.IsFalse(provider.collecting);
            app.SendMessage("OnApplicationFocus", true);
            Assert.AreEqual(1, provider.initializations, "In-flight initialization must be deduplicated.");
            consent.SavePreferences(false, false, false);
            provider.pending.SetResult(ServiceResult.Success());
            yield return null;
            Assert.IsFalse(provider.collecting, "Late initialization cannot undo consent withdrawal.");
            consent.SavePreferences(true, false, false);
            Assert.IsTrue(provider.collecting);
            Assert.AreEqual(1, provider.initializations);
            consent.SavePreferences(false, false, false);
            Assert.IsFalse(provider.collecting);
            Object.Destroy(app.gameObject);
            yield return null;
            consent.SavePreferences(true, false, false);
            Assert.AreEqual(1, provider.initializations, "Destroyed app must unsubscribe.");
        }

        [UnityTest]
        public IEnumerator AnalyticsStartsFromSavedConsentAndStopsWhenTheAppIsDestroyed()
        {
            var store = new DeletionConsentStore();
            new ConsentService(store).SavePreferences(true, false, false);
            var provider = new AnalyticsFixture();
            var app = new GameObject("AnalyticsSavedConsent").AddComponent<FrontierApp>();
            app.Init(null, AnalyticsServices(new ConsentService(store), provider));
            yield return null;
            Assert.AreEqual(1, provider.initializations);
            Assert.IsTrue(provider.collecting);
            Object.Destroy(app.gameObject);
            yield return null;
            Assert.IsFalse(provider.collecting);
        }

        [UnityTest]
        public IEnumerator AnalyticsFailedInitializationCanRetryOnReturningToTheApp()
        {
            var consent = new ConsentService(new DeletionConsentStore());
            consent.SavePreferences(true, false, false);
            var provider = new AnalyticsFixture { pending = new TaskCompletionSource<ServiceResult>() };
            var app = new GameObject("AnalyticsRetry").AddComponent<FrontierApp>();
            app.Init(null, AnalyticsServices(consent, provider));
            LogAssert.Expect(LogType.Warning, "Frontier: analytics initialization failed: Offline");
            provider.pending.SetResult(ServiceResult.Failed("Offline"));
            yield return null;
            Assert.IsFalse(provider.collecting);
            provider.pending = null;
            app.SendMessage("OnApplicationFocus", true);
            yield return null;
            Assert.AreEqual(2, provider.initializations);
            Assert.IsTrue(provider.collecting);
        }

        sealed class CloudFixture : ICloudSaveService
        {
            readonly RanksFixture auth;
            public int reads, writes;
            public CloudSaveRecord record = new CloudSaveRecord(false, "", "");
            public CloudFixture(RanksFixture authentication) { auth = authentication; }
            public bool IsConfigured { get { return true; } }
            public Task<ServiceResult> InitializeAsync() { return Task.FromResult(ServiceResult.Success()); }
            public Task<ServiceResult<CloudSaveRecord>> ReadAsync()
            {
                Assert.Greater(auth.signIns, 0, "Compare must sign in before reading.");
                reads++;
                return Task.FromResult(ServiceResult<CloudSaveRecord>.Success(record));
            }
            public Task<ServiceResult<CloudSaveRecord>> WriteAsync(string payload, string writeLock)
            {
                Assert.AreEqual(record.writeLock, writeLock);
                writes++;
                record = new CloudSaveRecord(true, payload, "cloud-test-lock");
                return Task.FromResult(ServiceResult<CloudSaveRecord>.Success(record));
            }
            public Task<ServiceResult> DeleteSaveAsync(string id) { throw new InvalidOperationException(); }
        }

        [UnityTest]
        public IEnumerator CloudCompareSignsInWithoutRanksAndBackupRequiresConfirmation()
        {
            new GameObject("CloudBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            yield return null;
            var consent = new ConsentService(new DeletionConsentStore());
            var auth = new RanksFixture();
            var cloud = new CloudFixture(auth);
            var unavailable = new UnavailableFrontierProvider();
            var services = new FrontierServices(consent, unavailable, unavailable, auth, auth, cloud,
                unavailable, unavailable, new LocalTimeService(), unavailable);
            rt.Ui.DebugSetServices(services);
            rt.Ui.DebugMenu("settings");
            Button Find(string key)
            {
                var label = rt.Ui.DebugRoot.Query<Label>().ToList().Find(l => l.text == UiText.Get(key));
                return label != null ? label.GetFirstAncestorOfType<Button>() : null;
            }
            void Press(string key)
            {
                var button = Find(key);
                Assert.IsNotNull(button, key);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            }
            Assert.IsNull(Find("cloud.compare"), "Cloud requests must remain behind online consent.");
            Assert.AreEqual(0, auth.signIns + cloud.reads + cloud.writes);
            consent.SavePreferences(false, false, true);
            rt.Ui.DebugMenu("settings");
            Press("cloud.compare");
            yield return null;
            Assert.AreEqual(1, auth.signIns);
            Assert.AreEqual(1, cloud.reads);
            Assert.AreEqual(0, cloud.writes);
            Assert.AreEqual(0, auth.submissions + auth.reads, "Cloud Save cannot publish ranks.");
            Assert.IsFalse(consent.Current.analyticsAllowed || consent.Current.adsAllowed);
            Press("cloud.create");
            yield return null;
            Assert.AreEqual(0, cloud.writes, "First click is a warning, not an upload.");
            Press("cloud.create.confirm");
            yield return null;
            Assert.AreEqual(1, cloud.writes);
            Assert.AreEqual(2, cloud.reads, "Confirm must reread before writing.");
            Assert.IsNotEmpty(cloud.record.payload);
            Assert.IsNotNull(Find("cloud.restore"));
        }

        sealed class DeletionFixture : IAuthService, ICloudSaveService
        {
            public string playerId = "deletion-test-player";
            public string CurrentPlayerId { get { return playerId; } }
            public bool IsConfigured { get { return true; } }
            public bool CanRecoverAccount { get { return false; } }
            public string RecoveryProviderName { get { return ""; } }
            public int cloudDeletes, accountDeletes;
            public TaskCompletionSource<ServiceResult> cloudReply;
            public Task<ServiceResult> InitializeAsync() { return Task.FromResult(ServiceResult.Success()); }
            public Task<ServiceResult<AuthIdentity>> SignInAnonymouslyAsync() { throw new InvalidOperationException("Deletion must not sign in."); }
            public Task<ServiceResult<AuthIdentity>> LinkRecoveryAccountAsync() { throw new InvalidOperationException("Deletion must not link."); }
            public Task<ServiceResult<AuthIdentity>> SignInWithRecoveryAccountAsync() { throw new InvalidOperationException("Deletion must not sign in."); }
            public Task<ServiceResult> DeleteAccountAsync(string expectedPlayerId)
            {
                Assert.AreEqual(playerId, expectedPlayerId);
                accountDeletes++;
                playerId = "";
                return Task.FromResult(ServiceResult.Success());
            }
            public Task<ServiceResult> DeleteSaveAsync(string expectedPlayerId)
            {
                Assert.AreEqual(playerId, expectedPlayerId);
                cloudDeletes++;
                return cloudReply.Task;
            }
            public Task<ServiceResult<CloudSaveRecord>> ReadAsync() { throw new InvalidOperationException("Deletion must not compare or restore."); }
            public Task<ServiceResult<CloudSaveRecord>> WriteAsync(string payload, string writeLock) { throw new InvalidOperationException("Deletion must not upload."); }
        }

        sealed class DeletionConsentStore : IConsentStore
        {
            ConsentPreferences value;
            public ConsentPreferences Load() { return value; }
            public void Save(ConsentPreferences preferences) { value = preferences; }
        }

        [UnityTest]
        public IEnumerator OnlineDeletionRequiresConfirmationAllowsCancelAndPreservesLocalProgress()
        {
            new GameObject("AccountDeletionBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            var provider = new DeletionFixture();
            var unavailable = new UnavailableFrontierProvider();
            var services = new FrontierServices(new ConsentService(new DeletionConsentStore()), unavailable, unavailable,
                provider, unavailable, provider, unavailable, unavailable, new LocalTimeService(), unavailable);
            rt.Ui.DebugSetServices(services);
            Assert.IsTrue(rt.State.Save());
            string savePath = Path.Combine(saveDir, SaveSchema.FileName);
            string localSave = File.ReadAllText(savePath);
            int shards = rt.State.ShardBalance;
            string planet = rt.State.planet.Id;
            void Press(string name)
            {
                var button = rt.Ui.DebugRoot.Q<Button>(name);
                Assert.IsNotNull(button, name);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            }
            rt.Ui.DebugMenu("settings");
            Press("settings-delete-account");
            Assert.AreEqual(0, provider.cloudDeletes + provider.accountDeletes);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("settings-delete-account-cancel"));
            Press("settings-delete-account-cancel");
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("settings-delete-account-cancel"));
            Press("settings-delete-account");
            rt.Ui.DebugReset();
            rt.Ui.DebugMenu("settings");
            Press("settings-delete-account");
            Assert.AreEqual(0, provider.cloudDeletes, "Closing Settings must discard the destructive confirmation.");
            provider.playerId = "different-test-player";
            Press("settings-delete-account");
            Assert.AreEqual(0, provider.cloudDeletes, "Changing accounts must require a new confirmation.");
            provider.cloudReply = new TaskCompletionSource<ServiceResult>();
            Press("settings-delete-account");
            Assert.AreEqual(1, provider.cloudDeletes);
            Assert.AreEqual(0, provider.accountDeletes);
            Assert.IsFalse(rt.Ui.DebugRoot.Q<Button>("settings-delete-account").enabledSelf);
            provider.cloudReply.SetResult(ServiceResult.Failed("Test cloud conflict"));
            yield return null;
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == "Test cloud conflict"));
            Assert.AreEqual(0, provider.accountDeletes);
            provider.cloudReply = new TaskCompletionSource<ServiceResult>();
            Press("settings-delete-account");
            Press("settings-delete-account");
            provider.cloudReply.SetResult(ServiceResult.Success());
            yield return null;
            Assert.AreEqual(2, provider.cloudDeletes);
            Assert.AreEqual(1, provider.accountDeletes);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("deletion.done")));
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("settings-delete-account"));
            Assert.AreEqual(shards, rt.State.ShardBalance);
            Assert.AreEqual(planet, rt.State.planet.Id);
            Assert.AreEqual(localSave, File.ReadAllText(savePath), "Online deletion cannot overwrite or erase local progress.");
            Assert.IsFalse(services.Consent.Current.onlineServicesAllowed, "Erasure cannot silently opt the player into online features.");
            rt.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator AudioSettingsSlidersApplyImmediatelyAndPersistAcrossPanelReopening()
        {
            bool hadEffects = PlayerPrefs.HasKey(Sfx.EffectsVolumeKey), hadMusic = PlayerPrefs.HasKey(Sfx.MusicVolumeKey);
            float effects = PlayerPrefs.GetFloat(Sfx.EffectsVolumeKey), music = PlayerPrefs.GetFloat(Sfx.MusicVolumeKey);
            try
            {
                new GameObject("AudioSettingsBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30f;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                for (int i = 0; i < 10; i++) yield return null;
                int shards = rt.State.ShardBalance;
                string planet = rt.State.planet.Id;
                rt.Ui.DebugMenu("settings");
                var effectsSlider = rt.Ui.DebugRoot.Q<Slider>("settings-effects-volume");
                var musicSlider = rt.Ui.DebugRoot.Q<Slider>("settings-music-volume");
                Assert.IsNotNull(effectsSlider);
                Assert.IsNotNull(musicSlider);
                effectsSlider.value = 0.25f;
                musicSlider.value = 0.75f;
                Assert.AreEqual(0.25f, Sfx.EffectsVolume);
                Assert.AreEqual(0.75f, Sfx.MusicVolume);
                Assert.AreSame(effectsSlider, rt.Ui.DebugRoot.Q<Slider>("settings-effects-volume"),
                    "Dragging must not rebuild the active slider.");
                foreach (var percent in new[] { 25, 75 })
                    Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                        .Exists(label => label.text == UiText.Get("settings.audio.percent", percent)));
                rt.Ui.DebugReset();
                rt.Ui.DebugMenu("settings");
                Assert.AreEqual(0.25f, rt.Ui.DebugRoot.Q<Slider>("settings-effects-volume").value);
                Assert.AreEqual(0.75f, rt.Ui.DebugRoot.Q<Slider>("settings-music-volume").value);
                rt.Ui.DebugRoot.Q<Slider>("settings-effects-volume").value = 0;
                Assert.AreEqual(0f, Sfx.EffectsVolume);
                Assert.AreEqual(0.75f, Sfx.MusicVolume);
                Assert.AreEqual(shards, rt.State.ShardBalance);
                Assert.AreEqual(planet, rt.State.planet.Id);
                rt.Ui.DebugReset();
            }
            finally
            {
                Sfx.EffectsVolume = effects;
                Sfx.MusicVolume = music;
                if (!hadEffects) PlayerPrefs.DeleteKey(Sfx.EffectsVolumeKey);
                if (!hadMusic) PlayerPrefs.DeleteKey(Sfx.MusicVolumeKey);
                PlayerPrefs.Save();
            }
        }

        [UnityTest]
        public IEnumerator AtlasTabsUseAuthoredStringsAndNavigationCannotGrantDiscoveriesOrResources()
        {
            new GameObject("AtlasStringBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            var before = new Dictionary<ResourceSO, int>();
            foreach (var resource in rt.Db.resources) before[resource] = rt.State.Count(resource);
            int shards = rt.State.ShardBalance;
            int discoveries = rt.State.AtlasDiscoveredCount("resource") + rt.State.AtlasDiscoveredCount("recipe")
                + rt.State.AtlasDiscoveredCount("structure") + rt.State.AtlasDiscoveredCount("enemy");
            string planet = rt.State.planet.Id;
            rt.Ui.DebugAtlas(0);
            bool HasText(string key) => rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get(key));
            void SelectTab(string key)
            {
                var tab = rt.Ui.DebugRoot.Query<FrontierTab>().ToList().Find(candidate => candidate.Caption == UiText.Get(key));
                Assert.IsNotNull(tab, key);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = tab; tab.SendEvent(submit); }
            }
            Assert.IsTrue(HasText("atlas.resource.where"));
            foreach (Frontier.Economy.ResourceCategory category in Enum.GetValues(typeof(Frontier.Economy.ResourceCategory)))
            {
                var picker = rt.Ui.DebugRoot.Q<DropdownField>();
                picker.index = (int)category;
                Assert.AreEqual(UiText.Get("resource.category." + category.ToString().ToLowerInvariant()),
                    rt.Ui.DebugRoot.Q<DropdownField>().value);
                Assert.IsTrue(HasText("atlas.resource.where"));
            }
            SelectTab("atlas.recipes");
            Assert.IsTrue(HasText("atlas.recipes.help"));
            Assert.IsTrue(HasText("atlas.recipe.input"));
            Assert.IsTrue(HasText("atlas.recipe.output"));
            SelectTab("atlas.worlds");
            Assert.IsTrue(HasText("atlas.worlds.help"));
            Assert.IsTrue(HasText("atlas.world.resources"));
            SelectTab("atlas.bestiary");
            Assert.IsTrue(HasText("atlas.enemy.unknown"));
            Assert.IsTrue(HasText("atlas.enemy.reveal"));
            SelectTab("atlas.structures");
            Assert.IsTrue(HasText("atlas.structure.unknown"));
            Assert.AreEqual(discoveries, rt.State.AtlasDiscoveredCount("resource") + rt.State.AtlasDiscoveredCount("recipe")
                + rt.State.AtlasDiscoveredCount("structure") + rt.State.AtlasDiscoveredCount("enemy"));
            foreach (var enemy in rt.Db.enemies) rt.State.RecordAtlasEnemySeen(enemy);
            rt.Ui.DebugAtlas(3);
            foreach (var enemy in rt.Db.enemies)
            {
                Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                    .Exists(label => label.text == UiText.Get("atlas.enemy.summary", enemy.minWave, enemy.threat)));
                if (enemy.rank == AlienRank.Boss)
                    Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                        .Exists(label => label.text == UiText.Get("atlas.enemy.boss-return", enemy.bossInterval)));
            }
            Assert.AreEqual(shards, rt.State.ShardBalance);
            foreach (var pair in before) Assert.AreEqual(pair.Value, rt.State.Count(pair.Key), pair.Key.id);
            Assert.AreEqual(planet, rt.State.planet.Id);
            rt.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator Goals_CollectsRealReward_AndRoutesToTheBuildShop()
        {
            new GameObject("GoalsTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime);
            for (int i = 0; i < 10; i++) yield return null;
            runtime.State.RecordHarvestRunCompleted();
            int shards = runtime.State.ShardBalance;
            runtime.Ui.DebugMenu("goals");
            Assert.IsNotNull(runtime.Ui.DebugRoot.Q("frontier-goals"));
            Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("goals.title")));
            var claim = runtime.Ui.DebugRoot.Q<Button>("objective-claim-first_harvest");
            Assert.IsNotNull(claim);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = claim; claim.SendEvent(submit); }
            Assert.IsTrue(runtime.State.ObjectiveClaimed("first_harvest"));
            Assert.AreEqual(shards + 5, runtime.State.ShardBalance);
            Assert.IsNull(runtime.Ui.DebugRoot.Q<Button>("objective-claim-first_harvest"));
            var action = runtime.Ui.DebugRoot.Q<Button>("objective-action-first_structure");
            Assert.IsNotNull(action);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = action; action.SendEvent(submit); }
            Assert.IsTrue(runtime.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == "BUILD"),
                "The next objective action should open the live Build shop.");
            runtime.Ui.DebugReset();
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator DeviceSimulatorPreviewWheelReachesWorldAndMapWithoutLegacyMouseInput()
        {
            var simulatorType = typeof(UnityEditor.DeviceSimulation.DeviceSimulatorPlugin).Assembly
                .GetType("UnityEditor.DeviceSimulation.SimulatorWindow", true);
            var window = UnityEditor.EditorWindow.GetWindow(simulatorType);
            window.Show();
            window.Focus();
            try
            {
                new GameObject("SimulatorWheelBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                deadline = Time.realtimeSinceStartup + 20;
                while (rt.Ui.DebugBusy && Time.realtimeSinceStartup < deadline) yield return null;
                rt.State.DismissFirstSessionGuide();
                rt.Ui.DebugReset();
                rt.Planet.Zoom01 = 0f;
                yield return new WaitForSecondsRealtime(1f);
                var view = window.rootVisualElement.Query<VisualElement>().ToList()
                    .FirstOrDefault(element => element.GetType().FullName == "UnityEditor.DeviceSimulation.DeviceView");
                Assert.IsNotNull(view, "Exercise Unity's actual Simulator preview, not a stand-in panel.");
                Assert.Greater(view.worldBound.width, 0f);
                string lastTarget = "";
                Assert.IsTrue(window.rootVisualElement.Query<Label>().ToList()
                    .Any(label => label.text.StartsWith("Scroll over the simulated screen")),
                    "Unity must discover and attach the Frontier Simulator plugin.");
                rt.Ui.DebugRoot.RegisterCallback<WheelEvent>(evt =>
                {
                    var target = evt.target as VisualElement;
                    lastTarget = target == null ? "(none)" : target.name + " at " + evt.mousePosition;
                }, TrickleDown.TrickleDown);
                void Wheel(float delta)
                {
                    using (var evt = WheelEvent.GetPooled(new Event { type = EventType.ScrollWheel,
                        mousePosition = view.worldBound.center, delta = new Vector2(0f, delta) }))
                    {
                        evt.target = view;
                        view.SendEvent(evt);
                    }
                }
                Wheel(-3f);
                yield return null;
                Assert.AreEqual(0.12f, rt.Planet.Zoom01, 0.001f,
                    "The actual Simulator preview tree must forward wheel events to the runtime panel.");
                Wheel(3f);
                yield return null;
                Assert.AreEqual(0f, rt.Planet.Zoom01, 0.001f);
                Wheel(3f);
                yield return null;
                Wheel(3f);
                Assert.IsTrue(rt.Ui.DebugMapMinimal, "Outward Simulator scrolling must enter the minimal map.");
                yield return new WaitForSecondsRealtime(0.8f);
                Wheel(-3f);
                yield return new WaitForSecondsRealtime(1.4f);
                Assert.IsFalse(rt.Ui.DebugMapOpen, "Simulator scrolling must also reach the map's return gesture. Last target: " + lastTarget);
                rt.Ui.DebugShop(0);
                yield return null;
                var shopScroll = rt.Ui.DebugRoot.Q<FrontierModal>().Q<ScrollView>();
                Assert.IsNotNull(shopScroll);
                float scrollBefore = shopScroll.scrollOffset.y;
                Wheel(30f);
                yield return null;
                Assert.Greater(shopScroll.scrollOffset.y, scrollBefore,
                    "Simulator wheel input over a shop must scroll its real content, not only be ignored by zoom.");
                Assert.IsFalse(rt.Ui.DebugMapOpen, "Wheel events over the shop must not leak into world zoom.");
            }
            finally { window.Close(); }
        }
#endif

        [UnityTest]
        public IEnumerator WorldOverzoomTransitionsToMinimalMapAndControlsStayOptional()
        {
            new GameObject("WorldZoomBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            yield return null;
            var skip = rt.Ui.DebugRoot.Q<Button>("intro-skip");
            if (skip != null)
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = skip; skip.SendEvent(submit); }
            deadline = Time.realtimeSinceStartup + 15;
            while (rt.Ui.DebugBusy && Time.realtimeSinceStartup < deadline) yield return null;
            rt.State.DismissFirstSessionGuide();
            rt.Ui.DebugReset();
            rt.Planet.Zoom01 = 0f;
            yield return new WaitForSecondsRealtime(0.7f);
            Vector3 orbit = rt.Camera.transform.position;
            var wheelTarget = rt.Ui.DebugRoot.Q("world-zoom-input");
            Assert.IsNotNull(wheelTarget);
            Assert.AreSame(wheelTarget, rt.Ui.DebugRoot.panel.Pick(rt.Ui.DebugRoot.worldBound.center),
                "The world background must receive real pointer wheel events, not only direct debug calls.");
            void Wheel(float delta, VisualElement target)
            {
                using (var evt = WheelEvent.GetPooled(new Event { type = EventType.ScrollWheel, delta = new Vector2(0, delta) }))
                { evt.target = target; target.SendEvent(evt); }
            }
            Wheel(-3f, wheelTarget);
            Assert.AreEqual(0.12f, rt.Planet.Zoom01, 0.001f, "Scroll up zooms toward the surface.");
            rt.Ui.DebugPollWorldWheel(1f, new Vector2(ScreenMetrics.Width / 2f, ScreenMetrics.Height / 2f));
            Assert.AreEqual(0.12f, rt.Planet.Zoom01, 0.001f, "Native and polled input must not double-count a frame.");
            yield return null;
            rt.Ui.DebugPollWorldWheel(1f, new Vector2(ScreenMetrics.Width / 2f, ScreenMetrics.Height / 2f));
            Assert.AreEqual(0.24f, rt.Planet.Zoom01, 0.001f,
                "The active legacy mouse-input path works without any UI Toolkit wheel event.");
            yield return null;
            rt.Ui.DebugPollWorldWheel(-1f, new Vector2(ScreenMetrics.Width / 2f, ScreenMetrics.Height / 2f));
            yield return null;
            Wheel(3f, wheelTarget);
            Assert.AreEqual(0f, rt.Planet.Zoom01, 0.001f, "Scroll down zooms toward orbit.");
            yield return null;
            Wheel(3f, wheelTarget);
            Assert.IsFalse(rt.Ui.DebugMapOpen);
            yield return null;
            Wheel(3f, wheelTarget);
            Assert.IsTrue(rt.Ui.DebugMapMinimal, "Continuing to scroll out opens the same minimal map as touch.");
            yield return new WaitForSecondsRealtime(0.8f);
            Wheel(-3f, rt.Ui.DebugRoot.Q("map-viewport"));
            yield return new WaitForSecondsRealtime(1.4f);
            Assert.IsFalse(rt.Ui.DebugMapOpen, "Scroll up at the closest minimal map level returns to the world.");
            rt.Ui.DebugReset();
            var placed = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            yield return null;
            rt.Ui.DebugTapStructure(placed);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q(className: "fr-popup"));
            rt.Ui.DebugWorldZoom(0.1f);
            Assert.AreEqual(0.1f, rt.Planet.Zoom01, 0.001f, "A selected structure must not block world zoom.");
            Assert.IsNull(rt.Ui.DebugRoot.Q(className: "fr-popup"), "Zooming the world dismisses its anchored popup.");
            rt.Ui.DebugWorldZoom(4f);
            Assert.AreEqual(1f, rt.Planet.Zoom01, "The old surface endpoint is the closest boundary.");
            rt.Ui.DebugWorldZoom(-1f);
            Assert.AreEqual(0f, rt.Planet.Zoom01);
            Assert.IsFalse(rt.Ui.DebugMapOpen, "Reaching the orbit boundary alone does not open the map.");
            rt.Ui.DebugWorldZoom(-0.1f);
            Assert.IsFalse(rt.Ui.DebugMapOpen, "Allow a little intentional overzoom.");
            rt.Ui.DebugWorldZoom(0.01f);
            rt.Ui.DebugWorldZoom(-0.25f);
            Assert.IsTrue(rt.Ui.DebugMapMinimal);
            var map = rt.Ui.DebugRoot.Q(className: "fr-map");
            Assert.Less(map.resolvedStyle.opacity, 1f, "Do not snap straight to a fully opaque map.");
            yield return new WaitForSecondsRealtime(0.8f);
            Assert.AreEqual(1f, rt.Planet.MapZoomBlend);
            Assert.AreEqual(0f, rt.Planet.Zoom01, "Map transition never changes the stored zoom endpoints.");
            Assert.AreEqual(DisplayStyle.None, rt.Ui.DebugRoot.Q(className: "fr-map-card").resolvedStyle.display);
            Assert.AreEqual(DisplayStyle.None, rt.Ui.DebugRoot.Q(className: "fr-map-search").resolvedStyle.display);
            Assert.AreEqual(DisplayStyle.Flex, rt.Ui.DebugRoot.Q("map-location-bar").resolvedStyle.display);
            var minimalAxes = rt.Ui.DebugMapOrbitAxes(rt.State.planet);
            Assert.AreEqual(0.65f, minimalAxes.y / minimalAxes.x, 0.0001f);
            var info = rt.Ui.DebugRoot.Q<Button>("map-show-controls");
            Assert.IsTrue(info.Query<Label>().ToList().Any(label => label.text == UiText.Get("map.controls")));
            Assert.AreEqual(DisplayStyle.Flex, rt.Ui.DebugRoot.Q<Button>("map-zoom-in").resolvedStyle.display);
            Assert.AreEqual(DisplayStyle.Flex, rt.Ui.DebugRoot.Q<Button>("map-zoom-out").resolvedStyle.display);
            double beforePan = rt.Ui.DebugMapCenterX;
            rt.Ui.DebugMapPan(20, 0);
            Assert.AreNotEqual(beforePan, rt.Ui.DebugMapCenterX, "The minimal chart remains pannable.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = info; info.SendEvent(submit); }
            yield return null;
            var fullAxes = rt.Ui.DebugMapOrbitAxes(rt.State.planet);
            Assert.AreEqual(minimalAxes.y / minimalAxes.x, fullAxes.y / fullAxes.x, 0.0001f,
                "Showing or hiding map info may resize the chart uniformly, never stretch its orbits vertically.");
            var hideInfo = rt.Ui.DebugRoot.Q<Button>("map-hide-controls");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = hideInfo; hideInfo.SendEvent(submit); }
            yield return null;
            var planetButton = rt.Ui.DebugRoot.Q<Button>("map-planet-" + rt.State.planet.Id);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = planetButton; planetButton.SendEvent(submit); }
            Assert.IsFalse(rt.Ui.DebugMapMinimal, "Selecting a planet reveals its controls.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = hideInfo; hideInfo.SendEvent(submit); }
            yield return null;
            var location = rt.Ui.DebugRoot.Q<Label>("map-location");
            Assert.AreEqual(UiText.Get("map.location.planet", rt.State.planet.Name, rt.State.planet.Star.Name), location.text);
            rt.Ui.DebugMapZoomStep(false);
            yield return new WaitForSecondsRealtime(0.65f);
            Assert.IsTrue(rt.Ui.DebugMapInNeighbors);
            Assert.AreEqual(UiText.Get("map.location.system", rt.State.planet.Star.Name), location.text);
            rt.Ui.DebugMapZoomStep(false);
            yield return new WaitForSecondsRealtime(0.65f);
            Assert.IsFalse(rt.Ui.DebugMapInNeighbors);
            StringAssert.Contains("Sector", location.text);
            var controls = rt.Ui.DebugRoot.Q<Button>("map-show-controls");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = controls; controls.SendEvent(submit); }
            yield return null;
            Assert.IsFalse(rt.Ui.DebugMapMinimal);
            Assert.AreEqual(DisplayStyle.Flex, rt.Ui.DebugRoot.Q(className: "fr-map-card").resolvedStyle.display);
            Assert.AreEqual(DisplayStyle.Flex, rt.Ui.DebugRoot.Q(className: "fr-map-search").resolvedStyle.display);
            var hide = rt.Ui.DebugRoot.Q<Button>("map-hide-controls");
            Assert.IsFalse(hide.worldBound.Overlaps(rt.Ui.DebugRoot.Q("map-switch-view").worldBound),
                "The clean-map action must not cover the map mode switch.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = hide; hide.SendEvent(submit); }
            Assert.IsTrue(rt.Ui.DebugMapMinimal);
            rt.Ui.DebugMapZoomStep(true);
            yield return new WaitForSecondsRealtime(0.65f);
            rt.Ui.DebugMapZoomStep(true);
            yield return new WaitForSecondsRealtime(0.65f);
            rt.Ui.DebugMapZoomStep(true);
            yield return new WaitForSecondsRealtime(1.4f);
            Assert.IsFalse(rt.Ui.DebugMapOpen, "Further inward zoom on the current system returns to the planet.");
            Assert.AreEqual(0f, rt.Planet.MapZoomBlend);
            Assert.AreEqual(orbit, rt.Camera.transform.position);
            rt.Ui.DebugShop(0);
            Wheel(30f, wheelTarget);
            Assert.IsFalse(rt.Ui.DebugMapOpen, "Shop scrolling must not trigger the wheel-to-map transition.");
            rt.Ui.DebugWorldZoom(-1f);
            Assert.IsFalse(rt.Ui.DebugMapOpen, "Scrolling a shop cannot trigger world zoom.");
            rt.Ui.DebugReset();
            rt.Ui.DebugWorldZoom(-1f);
            Assert.IsTrue(rt.Ui.DebugMapOpen);
            rt.Ui.DebugReset();
            yield return new WaitForSecondsRealtime(0.8f);
            Assert.IsFalse(rt.Ui.DebugMapOpen);
            Assert.AreEqual(0f, rt.Planet.MapZoomBlend, "Interrupting an entry restores the world camera.");
        }

        [UnityTest]
        public IEnumerator MinigameControlsFitNarrowPanelsWithoutClippingHoldButtons()
        {
            new GameObject("NarrowMinigamesBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            foreach (MinigameKind kind in Enum.GetValues(typeof(MinigameKind)))
            {
                Assert.IsTrue(rt.Ui.DebugGather(kind));
                var controls = rt.Ui.DebugRoot.Q(className: "fr-minigame-controls");
                controls.parent.style.width = 480;
                yield return null;
                yield return null;
                Assert.AreEqual(controls.parent.contentRect.width, controls.resolvedStyle.width, 1, kind.ToString());
                Vector2 panelOrigin = RuntimePanelUtils.ScreenToPanel(controls.panel, Vector2.zero);
                Vector2 panelOffset = RuntimePanelUtils.ScreenToPanel(controls.panel, new Vector2(100f, 0f));
                float unitsPerDp = Mathf.Abs(panelOffset.x - panelOrigin.x) * ScreenMetrics.Density / 100f;
                Assert.Greater(unitsPerDp, 0f);
                foreach (var button in controls.Query<Button>().ToList())
                {
                    Assert.LessOrEqual(button.worldBound.xMax, controls.worldBound.xMax + 1, kind.ToString());
                    Assert.GreaterOrEqual(button.worldBound.xMin, controls.worldBound.xMin - 1, kind.ToString());
                    Assert.GreaterOrEqual(button.worldBound.yMin, controls.worldBound.yMin - 1, kind.ToString());
                    Assert.LessOrEqual(button.worldBound.yMax, controls.worldBound.yMax + 1, kind.ToString());
                    Assert.GreaterOrEqual(button.worldBound.width / unitsPerDp, 48f, button.name + " width in physical dp");
                    Assert.GreaterOrEqual(button.worldBound.height / unitsPerDp, 48f, button.name + " height in physical dp");
                    Assert.AreEqual(WhiteSpace.NoWrap, button.resolvedStyle.whiteSpace);
                    if (string.IsNullOrEmpty(button.text)) continue;
                    var textSize = button.MeasureTextSize(button.text, 0,
                        VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
                    Assert.LessOrEqual(textSize.x, button.contentRect.width + 1, button.name + " must fit its whole label");
                    Assert.LessOrEqual(textSize.y, button.contentRect.height + 1, button.name);
                }
            }
        }

        sealed class PurchaseStoreFixture : IPurchaseService
        {
            public bool IsConfigured => true;
            public int fetches, recoveries, purchases;
            public TaskCompletionSource<ServiceResult<PurchaseReceipt>> payment;
            public Task<ServiceResult> InitializeAsync() => Task.FromResult(ServiceResult.Success());
            public Task<ServiceResult<IReadOnlyList<StoreProduct>>> FetchProductsAsync(IReadOnlyList<string> ids)
            {
                fetches++;
                return Task.FromResult(ServiceResult<IReadOnlyList<StoreProduct>>.Success(
                    ids.Select(id => new StoreProduct(id, "LOCAL 1.23", "Store pack")).ToArray()));
            }
            public Task<ServiceResult<IReadOnlyList<PurchaseReceipt>>> RestoreAsync()
            {
                recoveries++;
                return Task.FromResult(ServiceResult<IReadOnlyList<PurchaseReceipt>>.Success(Array.Empty<PurchaseReceipt>()));
            }
            public Task<ServiceResult<PurchaseReceipt>> PurchaseAsync(string id)
            {
                purchases++;
                payment = new TaskCompletionSource<ServiceResult<PurchaseReceipt>>();
                return payment.Task;
            }
        }

        [UnityTest]
        public IEnumerator ShardStoreUsesLocalizedPricesAndNeverGrantsFromButtonPressOrCancellation()
        {
            new GameObject("ShardStoreBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Ui.DebugMenu("shards");
            var packs = rt.State.db.shardRules.data.packs;
            foreach (var pack in packs)
            {
                var button = rt.Ui.DebugRoot.Q<Button>("shard-pack-buy-" + pack.id);
                Assert.IsNotNull(button);
                Assert.IsFalse(button.enabledSelf, "Unconfigured native payments must not open a fake store.");
            }
            Assert.AreEqual(UiText.Get("shards.store.setup"), rt.Ui.DebugRoot.Q<Label>("shard-store-status").text);
            yield return null;
            yield return null;
            Assert.AreEqual(WhiteSpace.Normal, rt.Ui.DebugRoot.Q<Label>("shard-store-status").resolvedStyle.whiteSpace);
            var unavailable = new UnavailableFrontierProvider();
            var store = new PurchaseStoreFixture();
            rt.Ui.DebugSetServices(new FrontierServices(new ConsentService(new DeletionConsentStore()),
                unavailable, store, unavailable, unavailable, unavailable, unavailable, unavailable,
                new LocalTimeService(), unavailable));
            rt.Ui.DebugMenu("shards");
            int before = rt.State.ShardBalance;
            void Press(string name)
            {
                var button = rt.Ui.DebugRoot.Q<Button>(name);
                Assert.IsNotNull(button, name);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            }
            Press("shard-store-connect");
            yield return null;
            Assert.AreEqual(1, store.fetches);
            Assert.AreEqual(1, store.recoveries);
            var buy = rt.Ui.DebugRoot.Q<Button>("shard-pack-buy-" + packs[0].id);
            Assert.IsTrue(buy.enabledSelf);
            StringAssert.Contains("LOCAL 1.23", buy.text);
            Assert.AreEqual(before, rt.State.ShardBalance);
            Press(buy.name);
            Assert.AreEqual(1, store.purchases);
            Assert.AreEqual(before, rt.State.ShardBalance);
            foreach (var pack in packs)
                Assert.IsFalse(rt.Ui.DebugRoot.Q<Button>("shard-pack-buy-" + pack.id).enabledSelf);
            store.payment.SetResult(ServiceResult<PurchaseReceipt>.Failed("Test payment cancelled"));
            yield return null;
            Assert.AreEqual(before, rt.State.ShardBalance);
            Assert.AreEqual("Test payment cancelled", rt.Ui.DebugRoot.Q<Label>("shard-store-status").text);
            Assert.IsFalse(rt.Ui.DebugRoot.Q<Button>(buy.name).enabledSelf, "Retry delivery before another payment.");
        }

        [UnityTest]
        public IEnumerator DevelopmentAdOfferShowsCountdownAndSettlesOnlyAfterOptIn()
        {
            new GameObject("DevelopmentAdBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var unavailable = new UnavailableFrontierProvider();
            var services = new FrontierServices(new ConsentService(new DeletionConsentStore()),
                new DevelopmentAdsPreview(), unavailable, unavailable, unavailable,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable);
            rt.Ui.DebugSetServices(services);
            Assert.AreEqual(5, ((IRewardedAdPreview)services.Ads).PreviewSeconds);
            rt.Ui.DebugMenu("shards");
            int before = rt.State.ShardBalance;
            Assert.IsNull(rt.Ui.DebugRoot.Q("development-ad-preview"));
            void Press(string name)
            {
                var button = rt.Ui.DebugRoot.Q<Button>(name);
                Assert.IsNotNull(button, name);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            }
            Press("shards-watch-ad");
            Press("rewarded-consent-cancel");
            yield return null;
            Assert.AreEqual(before, rt.State.ShardBalance);
            Assert.IsNull(rt.Ui.DebugRoot.Q("development-ad-preview"));
            Press("shards-watch-ad");
            Press("rewarded-consent-allow");
            deadline = Time.realtimeSinceStartup + 3;
            while (rt.Ui.DebugRoot.Q("development-ad-preview") == null && Time.realtimeSinceStartup < deadline) yield return null;
            var preview = rt.Ui.DebugRoot.Q("development-ad-preview");
            Assert.IsNotNull(preview);
            Assert.IsTrue(preview.Query<Label>().ToList().Any(label => label.text == UiText.Get("reward.preview-title")));
            Assert.AreEqual(before, rt.State.ShardBalance);
            yield return new WaitForSecondsRealtime(1);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("development-ad-preview"));
            deadline = Time.realtimeSinceStartup + 8;
            while (rt.Ui.DebugRoot.Q("development-ad-preview") != null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsNull(rt.Ui.DebugRoot.Q("development-ad-preview"));
            Assert.Greater(rt.State.ShardBalance, before);
            int after = rt.State.ShardBalance;
            rt.Ui.DebugMenu("shards");
            yield return null;
            Assert.AreEqual(after, rt.State.ShardBalance, "Refreshing an offer never grants a second reward.");
        }

        [UnityTest]
        public IEnumerator ShortageAdShowsAnExactOptInResupplyBeforeGrantingAnything()
        {
            new GameObject("ShortageAdBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var unavailable = new UnavailableFrontierProvider();
            var services = new FrontierServices(new ConsentService(new DeletionConsentStore()),
                new DevelopmentAdsPreview(), unavailable, unavailable, unavailable,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable);
            rt.Ui.DebugSetServices(services);
            var wood = rt.Db.FindResource("wood");
            rt.State.Add(wood, 1, false);
            rt.State.backpack.Clear();
            int needed = Math.Min(7, Math.Max(1, wood.stackSize / 4));
            rt.Ui.DebugShortage(wood, needed);
            yield return null;
            void Press(string name)
            {
                var button = rt.Ui.DebugRoot.Q<Button>(name);
                Assert.IsNotNull(button, name);
                Assert.IsTrue(button.enabledInHierarchy, name);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            }
            var watch = rt.Ui.DebugRoot.Q<Button>("shortage-watch-ad");
            Assert.IsNotNull(watch);
            Assert.AreEqual(UiText.Get("reward.supply-watch", needed, wood.LocalizedName),
                watch.Q<Label>(className: "fr-btn-label").text);
            Press("shortage-watch-ad");
            Press("rewarded-consent-cancel");
            yield return null;
            Assert.AreEqual(0, rt.State.Count(wood));
            Assert.IsNull(rt.State.GameplayReward);
            yield return new WaitForSecondsRealtime(1.1f);
            Press("shortage-watch-ad");
            Press("rewarded-consent-allow");
            deadline = Time.realtimeSinceStartup + 3;
            while (rt.Ui.DebugRoot.Q("development-ad-preview") == null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("development-ad-preview"));
            Assert.AreEqual(0, rt.State.Count(wood));
            deadline = Time.realtimeSinceStartup + 8;
            while (rt.State.Count(wood) == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.AreEqual(needed, rt.State.Count(wood));
            Assert.AreEqual("settled", rt.State.GameplayReward.state);
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("shortage-watch-ad"), "The offer disappears once the shortfall is filled.");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shortage-overlay"), "Resupply should return to the same resource help.");
        }

        [UnityTest]
        public IEnumerator UpgradePopupShowsActualCurrentAndNextAppearanceIncludingTheEquippedTheme()
        {
            new GameObject("UpgradePreviewBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var gun = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Gunner), 0, 1);
            rt.Ui.DebugTapStructure(gun);
            yield return null;
            var row = rt.Ui.DebugRoot.Q("structure-upgrade-appearance");
            Assert.IsNotNull(row);
            var current = row.Q<Image>("structure-upgrade-preview-1");
            var next = row.Q<Image>("structure-upgrade-preview-2");
            Assert.IsNotNull(current.image);
            Assert.IsNotNull(next.image);
            Assert.AreNotSame(current.image, next.image);
            var firstPixels = ((Texture2D)current.image).GetPixels32();
            var secondPixels = ((Texture2D)next.image).GetPixels32();
            Assert.IsTrue(firstPixels.Any(pixel => pixel.a > 32), "Current model must render, not an empty icon.");
            Assert.IsTrue(secondPixels.Any(pixel => pixel.a > 32), "Next model must render.");
            Assert.IsFalse(firstPixels.SequenceEqual(secondPixels), "A newly added barrel must change the actual picture.");
            Assert.IsTrue(row.Query<Label>().ToList().Any(label => label.text == "->"));
            rt.State.DebugSetShards(10000);
            Assert.IsTrue(rt.State.PurchaseBuildingTheme("galaxy", rt.State.BuildingThemePrice("galaxy"), out _));
            yield return null;
            rt.Ui.DebugTapStructure(gun);
            yield return null;
            row = rt.Ui.DebugRoot.Q("structure-upgrade-appearance");
            Assert.IsNotNull(row);
            var themed = ((Texture2D)row.Q<Image>("structure-upgrade-preview-1").image).GetPixels32();
            Assert.IsFalse(firstPixels.SequenceEqual(themed), "Preview includes the equipped paint and star details.");
            rt.Ui.DebugReset();
            yield return null;
            Assert.IsNull(GameObject.Find("UpgradeSnapshot"), "Snapshot models and cameras must be released immediately.");
        }

        [UnityTest]
        public IEnumerator StructureLevelAccentsArePerInstanceAndDoNotRecolorWoodOrFoundations()
        {
            new GameObject("StructureAccentBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            var lumber = rt.Db.StructureOfKind(StructureKind.Lumber);
            var mine = rt.Db.StructureOfKind(StructureKind.Mine);
            var first = rt.State.DebugPlace(lumber, 0, 1);
            var second = rt.State.DebugPlace(mine, 1, 5);
            Assert.IsNotNull(first);
            Assert.IsNotNull(second);
            yield return null;
            void Check(StructureSO definition, int level)
            {
                var anchor = rt.Planet.Spin.Find("Struct_" + definition.id);
                var materials = anchor.GetComponentsInChildren<MeshRenderer>()
                    .SelectMany(renderer => renderer.sharedMaterials).Where(material => material != null).ToList();
                var accent = materials.First(material => material.name == "Structure_Accent");
                Assert.Less(Vector4.Distance(StructureAppearance.ThemeAccent(rt.State.BuildingTheme,
                    StructureAppearance.AccentForLevel(level)), accent.GetColor("_BaseColor")), 0.0001f);
                var foundation = materials.First(material => material.name == "Structure_Base");
                Assert.Less(Vector4.Distance((Color)new Color32(18, 21, 24, 255), foundation.GetColor("_BaseColor")), 0.0001f);
                if (definition == lumber)
                {
                    var wood = materials.First(material => material.name == "Structure_Wood").GetColor("_BaseColor");
                    Assert.Greater(wood.r, wood.g);
                    Assert.Greater(wood.g, wood.b);
                }
            }
            Check(lumber, 1);
            Check(mine, 5);
            rt.State.DebugSetStructureLevel(first, 9);
            yield return null;
            yield return null;
            Check(lumber, 9);
            Check(mine, 5);
            rt.State.DebugSetShards(10000);
            Assert.IsTrue(rt.State.PurchaseBuildingTheme("galaxy", 10000, out _));
            yield return null;
            yield return null;
            Check(lumber, 9);
            Check(mine, 5);
            Assert.AreEqual(9, first.level);
            Assert.AreEqual(12, rt.Planet.Spin.Find("Struct_" + lumber.id).GetComponentsInChildren<Transform>()
                .Count(part => part.name == "GalaxyStar"));
            var source = ModelLibrary.Prefab(lumber.modelKey).GetComponent<MeshRenderer>().sharedMaterials
                .First(material => material.name == "Structure_Accent");
            Assert.Less(Vector4.Distance(StructureAppearance.AccentForLevel(1), source.GetColor("_BaseColor")), 0.0001f,
                "Instance upgrades must not edit the shared model or its level-one shop picture.");
        }

        [UnityTest]
        public IEnumerator ResearchXpOverlaysKeepTrackingInteractiveAndDisappearAtTheRequiredLevel()
        {
            new GameObject("ResearchLocksBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.State.DebugSetLevel(1);
            rt.Ui.DebugResearch();
            yield return null;
            ResearchNodeSO locked = null;
            foreach (var node in rt.Db.research)
            {
                if (node.data.tier <= 1 || rt.State.IsResearched(node.data.id)) continue;
                var card = rt.Ui.DebugRoot.Q("research-" + node.data.id);
                var overlay = card.Q("research-xp-lock");
                Assert.IsNotNull(overlay, node.data.id);
                Assert.IsTrue(overlay.Query<Label>().ToList().Exists(label =>
                    label.text == UiText.Get("research.xp-lock", node.data.tier)));
                var track = card.Q<Button>("track-research-" + node.data.id);
                Assert.IsTrue(track.enabledInHierarchy, "XP gates must not disable explicit tracking.");
                Assert.AreEqual(card, track.parent);
                Assert.IsTrue(track.ClassListContains("fr-star-action"));
                Assert.AreEqual(0, card.Query(className: "fr-project-gates").ToList().Count);
                if (locked == null) locked = node;
            }
            Assert.IsNotNull(locked);
            var star = rt.Ui.DebugRoot.Q<Button>("track-research-" + locked.data.id);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = star; star.SendEvent(submit); }
            yield return null;
            star = rt.Ui.DebugRoot.Q<Button>("track-research-" + locked.data.id);
            Assert.IsTrue(star.ClassListContains("fr-project-track-on"));
            Assert.AreEqual(Resources.Load<VectorImage>("Frontier/Icons/star-filled"),
                star.Q(className: "fr-icon").resolvedStyle.backgroundImage.vectorImage);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = star; star.SendEvent(submit); }
            Assert.IsFalse(rt.State.HasTrackedProject);
            rt.State.DebugSetLevel(locked.data.tier);
            yield return null;
            Assert.IsNull(rt.Ui.DebugRoot.Q("research-" + locked.data.id).Q("research-xp-lock"));
            Assert.IsFalse(rt.State.CanResearch(locked), "Removing an XP overlay does not bypass the lab, prerequisites or costs.");
        }

        [UnityTest]
        public IEnumerator SylvaUsesAuthoredOceanAndLandAndDebrisEmbedsInTheRenderedTerrain()
        {
            new GameObject("TerrainContactBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Planet.Frozen = true;
            yield return null;
            MeshRenderer land = null, ocean = null;
            foreach (var renderer in rt.Planet.Spin.GetComponentsInChildren<MeshRenderer>())
            {
                if (renderer.name == "Icosphere") land = renderer;
                if (renderer.name == "Icosphere.001") ocean = renderer;
            }
            Assert.IsNotNull(land);
            Assert.IsNotNull(ocean);
            Assert.AreNotSame(land.sharedMaterial, ocean.sharedMaterial);
            void CheckPalette()
            {
                Color water = ocean.sharedMaterial.GetColor("_BaseColor");
                Color ground = land.sharedMaterial.GetColor("_BaseColor");
                Assert.Greater(water.b, water.g * 2f);
                Assert.Greater(ground.g, ground.b * 2f);
                foreach (var material in new[] { land.sharedMaterial, ocean.sharedMaterial })
                {
                    Assert.AreEqual(0f, material.GetFloat("_LandMix"), "Geometry, not a painted pattern, defines continents.");
                    Assert.AreEqual(material.GetColor("_BaseColor"), material.GetColor("_AltColor"));
                    Assert.AreEqual(0f, material.GetFloat("_CloudCoverage"), "No painted white patches on Earth.");
                }
                var shell = rt.Planet.Root.Find("Atmosphere");
                Assert.AreEqual(Vector3.one * rt.Planet.Current.AtmosphereScale, shell.localScale,
                    "Earth keeps the same authored atmosphere diameter as the other planets.");
                Assert.AreEqual(PlanetData.StandardAtmosphereScale, shell.localScale.x, 0.001f);
                var atmosphere = shell.GetComponent<MeshRenderer>().sharedMaterial.GetColor("_Color");
                Assert.AreEqual(atmosphere.r, atmosphere.g, 0.001f);
                Assert.AreEqual(atmosphere.g, atmosphere.b, 0.001f);
            }
            CheckPalette();
            rt.Planet.SetTerraformingStage(3);
            CheckPalette();
            int debris = 0;
            foreach (Transform anchor in rt.Planet.Spin)
            {
                if (!anchor.name.StartsWith("Obstacle_", StringComparison.Ordinal)) continue;
                debris++;
                Vector3 direction = anchor.localPosition.normalized;
                Vector3 terrain = rt.Planet.TerrainPoint(direction);
                Assert.AreEqual(0.05f, Vector3.Dot(terrain - anchor.localPosition, direction), 0.003f,
                    anchor.name + " should be slightly embedded in the actual mesh surface.");
            }
            Assert.Greater(debris, 0);
            float min = float.MaxValue, max = 0;
            for (int i = 0; i < 80; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / 80f;
                float angle = i * 2.399963f;
                var direction = new Vector3(Mathf.Cos(angle) * Mathf.Sqrt(1f - y * y), y,
                    Mathf.Sin(angle) * Mathf.Sqrt(1f - y * y));
                float radius = rt.Planet.TerrainPoint(direction).magnitude;
                min = Mathf.Min(min, radius); max = Mathf.Max(max, radius);
            }
            Assert.Greater(max - min, 0.005f, "Local terrain sampling must see raised land, not only the approximation sphere.");
            foreach (string id in new[] { "arbor", "mire", "kaos" })
            {
                var planet = rt.State.universe.Get(id);
                rt.State.DebugTeleport(planet);
                rt.Planet.Show(planet, false);
                yield return null;
                int count = 0;
                foreach (Transform anchor in rt.Planet.Spin)
                {
                    if (!anchor.name.StartsWith("Obstacle_", StringComparison.Ordinal)) continue;
                    count++;
                    Vector3 direction = anchor.localPosition.normalized;
                    Assert.AreEqual(0.05f,
                        Vector3.Dot(rt.Planet.TerrainPoint(direction) - anchor.localPosition, direction), 0.003f,
                        id + ": spawn placement must survive the planet's first-frame scale update.");
                }
                Assert.AreEqual(rt.State.ObstaclesOn(planet).Count, count, id);
            }
        }

        [UnityTest]
        public IEnumerator StartupIntroCannotSkipOrbitAndRepeatArrivalOmitsTheLogoWithoutProgression()
        {
            Assert.IsFalse(TravelPrefs.IntroSeen);
            new GameObject("IntroTestBootstrap").AddComponent<FrontierBootstrap>();
            UIRoot ui = null;
            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                ui = Object.FindFirstObjectByType<UIRoot>();
                if (ui != null && ui.DebugRoot != null && ui.DebugRoot.Q("intro-logo") != null) break;
                yield return null;
            }
            Assert.IsNotNull(ui);
            Assert.IsNotNull(ui.DebugRoot.Q("intro-logo"));
            Assert.IsNull(FrontierRuntime.Current, "Runtime readiness must wait for the intro to release input.");
            Assert.IsFalse(TravelPrefs.IntroSeen);
            var state = GameState.I;
            string planet = state.planet.Id;
            int fuel = state.Count(state.db.fuel), level = state.PlayerLevel, slots = state.SlotsUsed;
            Assert.IsNull(ui.DebugRoot.Q("intro-skip"));
            Assert.IsTrue(ui.HandleBack(), "Back is consumed without skipping the first-launch presentation.");
            Assert.IsNull(FrontierRuntime.Current);
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime);
            Assert.IsTrue(TravelPrefs.IntroSeen);
            Assert.IsTrue(runtime.Planet.Root.gameObject.activeSelf);
            Assert.IsTrue(runtime.Surface.gameObject.activeSelf);
            Assert.IsNull(ui.DebugRoot.Q("arrival-intro"));
            Vector3 cameraOrigin = runtime.Camera.transform.position;

            bool repeatComplete = false;
            IEnumerator RepeatArrival()
            {
                yield return ui.PlayArrivalIntro(false);
                repeatComplete = true;
            }
            ui.StartCoroutine(RepeatArrival());
            yield return null;
            Assert.IsNull(ui.DebugRoot.Q("intro-logo"), "Repeat launches use the short arrival, not the logo sequence.");
            Assert.IsNull(ui.DebugRoot.Q<Button>("travel-skip-cinematic"));
            Assert.IsTrue(ui.HandleBack(), "Back cannot skip the orbital approach.");
            Assert.IsFalse(repeatComplete);
            float revealDeadline = Time.realtimeSinceStartup + 7f;
            do
            {
                yield return null;
            }
            while ((!repeatComplete ||
                Mathf.Abs(ui.DebugRoot.Q<VisualElement>(className: "fr-topbar").resolvedStyle.translate.y) > 0.01f ||
                Mathf.Abs(ui.DebugRoot.Q<VisualElement>(className: "fr-dock").resolvedStyle.translate.y) > 0.01f) &&
                Time.realtimeSinceStartup < revealDeadline);
            Assert.IsTrue(repeatComplete, "The full repeat arrival must finish and release input.");
            Assert.AreEqual(planet, state.planet.Id);
            Assert.AreEqual(fuel, state.Count(state.db.fuel));
            Assert.AreEqual(level, state.PlayerLevel);
            Assert.AreEqual(slots, state.SlotsUsed);
            Assert.AreEqual(cameraOrigin, runtime.Camera.transform.position,
                "The unskippable arrival must restore the camera after touchdown.");
            Assert.IsNull(ui.DebugRoot.Q("arrival-intro"));
            Assert.IsNull(ui.DebugRoot.Q("travel-skip-cinematic"));
            Assert.IsNull(Object.FindFirstObjectByType<ShipRig>());
            Assert.AreEqual(0f, ui.DebugRoot.Q<VisualElement>(className: "fr-topbar").resolvedStyle.translate.y, 0.01f);
            Assert.AreEqual(0f, ui.DebugRoot.Q<VisualElement>(className: "fr-dock").resolvedStyle.translate.y, 0.01f);
            Vector3 naturalCameraOrigin = runtime.Camera.transform.position;
            bool naturalArrivalComplete = false, observedTouchdownImpulse = false, observedLandingBoost = false, observedBoostCutoff = false;
            IEnumerator NaturalArrival()
            {
                yield return ui.PlayArrivalIntro(false);
                naturalArrivalComplete = true;
            }
            ui.StartCoroutine(NaturalArrival());
            bool flewLeft = false, flewRight = false, flewBelow = false, observedCruise = false;
            float arrivalStarted = Time.realtimeSinceStartup;
            float naturalDeadline = arrivalStarted + 7f;
            while (!naturalArrivalComplete && Time.realtimeSinceStartup < naturalDeadline)
            {
                if (Vector3.Distance(naturalCameraOrigin, runtime.Camera.transform.position) > 0.0001f)
                    observedTouchdownImpulse = true;
                var lander = Object.FindFirstObjectByType<ShipRig>();
                if (lander != null)
                {
                    Assert.IsNull(ui.DebugRoot.Q("travel-skip-cinematic"));
                    Assert.IsTrue(ui.HandleBack(), "Repeated Back presses must never end the flight.");
                    observedLandingBoost |= lander.LandingThrust > 0.4f;
                    observedBoostCutoff |= observedLandingBoost && lander.LandingThrust == 0f;
                    var center = runtime.Planet.Spin.position;
                    var shipScreen = runtime.Camera.WorldToViewportPoint(lander.transform.position);
                    var centerScreen = runtime.Camera.WorldToViewportPoint(center);
                    flewLeft |= shipScreen.x < centerScreen.x - 0.1f;
                    flewRight |= shipScreen.x > centerScreen.x + 0.1f;
                    flewBelow |= shipScreen.y < centerScreen.y - 0.1f;
                    observedCruise |= lander.Throttle > 0.4f && lander.Gear < 0.1f;
                    var air = lander.transform.Find("Hull/LandingAir_1");
                    if (air != null && lander.LandingThrust > 0f)
                        Assert.Greater(Vector3.Dot(-air.forward, -lander.transform.up), 0.99f);
                    if (lander.Gear == 1f && lander.Throttle == 0f)
                    {
                        Assert.Greater(shipScreen.y, centerScreen.y);
                        Assert.Greater(Vector3.Dot(lander.transform.forward, runtime.Camera.transform.right), 0.99f);
                    }
                }
                yield return null;
            }
            Assert.IsTrue(naturalArrivalComplete, "The natural arrival must finish and release input.");
            Assert.Greater(Time.realtimeSinceStartup - arrivalStarted, 4.6f);
            Assert.IsTrue(flewLeft && flewRight && flewBelow, "The ship makes a full loop, not just a vertical drop.");
            Assert.IsTrue(observedCruise, "The orbital approach flies with retracted gear and rear engines.");
            Assert.IsTrue(observedTouchdownImpulse, "Touchdown should produce a visible, bounded camera settle.");
            Assert.IsTrue(observedLandingBoost);
            Assert.IsTrue(observedBoostCutoff, "Air boosters shut off at touchdown.");
            Assert.AreEqual(planet, state.planet.Id);
            Assert.AreEqual(fuel, state.Count(state.db.fuel));
            Assert.AreEqual(naturalCameraOrigin, runtime.Camera.transform.position,
                "The camera must settle back to its exact origin.");
            var menu = ui.DebugRoot.Q<Button>("menu-button");
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = menu;
                menu.SendEvent(submit);
            }
            Assert.IsNotNull(ui.DebugRoot.Q<VisualElement>(className: "fr-menu-grid"),
                "Input must be released after either intro variant.");
        }

        [UnityTest]
        public IEnumerator Bootstrap_SurvivesAStateChangeWithTheUiAttached()
        {
            var host = new GameObject("TestBootstrap");
            host.AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime, "FrontierBootstrap did not publish a FrontierRuntime within 30 s");
            Assert.AreEqual(0, runtime.Camera.cullingMask & (1 << 31),
                "Offscreen Hyperspace rig geometry must not render a second time through the world camera.");

            var destination = runtime.State.universe.Get(runtime.Db.planets[1].id);
            Assert.AreNotSame(runtime.State.planet, destination);
            runtime.State.DebugTeleport(destination);
            for (int i = 0; i < 5; i++) yield return null;
            Assert.AreSame(destination, runtime.State.planet);
        }

        [UnityTest]
        public IEnumerator QualitySettings_UpdateLiveCamera_AndBoundHarvestAndTravelSurfaces()
        {
            bool hadQuality = PlayerPrefs.HasKey(PresentationQuality.QualityKey);
            bool hadFps = PlayerPrefs.HasKey(PresentationQuality.FrameRateKey);
            int quality = PlayerPrefs.GetInt(PresentationQuality.QualityKey), fps = PlayerPrefs.GetInt(PresentationQuality.FrameRateKey);
            int originalTarget = Application.targetFrameRate, originalVsync = QualitySettings.vSyncCount;
            MinigameStage stage = null;
            Hyperspace.View.HyperspaceScene travel = null;
            try
            {
                PresentationQuality.Preset = QualityPreset.Automatic;
                PresentationQuality.FrameRate = 0;
                new GameObject("QualityTestBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30f;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var runtime = FrontierRuntime.Current;
                Assert.IsNotNull(runtime);
                for (int i = 0; i < 10; i++) yield return null;
                runtime.Ui.DebugMenu("settings");
                var button = runtime.Ui.DebugRoot.Q<Button>("settings-quality");
                Assert.IsNotNull(button);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
                Assert.AreEqual(QualityPreset.Low, PresentationQuality.Preset, "The real settings action should select Low after Automatic.");
                Assert.IsFalse(runtime.Camera.allowHDR, "Low must disable HDR/post cost on the live camera.");
                Assert.AreEqual(30, Application.targetFrameRate);

                var frameButton = runtime.Ui.DebugRoot.Q<Button>("settings-frame-rate");
                Assert.IsNotNull(frameButton);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = frameButton; frameButton.SendEvent(submit); }
                Assert.AreEqual(30, PresentationQuality.FrameRate);
                frameButton = runtime.Ui.DebugRoot.Q<Button>("settings-frame-rate");
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = frameButton; frameButton.SendEvent(submit); }
                Assert.AreEqual(60, Application.targetFrameRate);

                stage = MinigameStage.Create(Color.black);
                Assert.IsTrue(stage.Resize(2340, 1080));
                Assert.AreEqual(768, stage.rt.width);
                Assert.LessOrEqual(stage.rt.height, 768);
                Assert.IsFalse(stage.cam.allowHDR);
                travel = new Hyperspace.View.HyperspaceScene(runtime.Camera.transform);
                Assert.LessOrEqual(travel.Texture.width, 768);
                Assert.LessOrEqual(travel.Texture.height, 768);
                Assert.IsTrue(travel.Texture.IsCreated());
                PresentationQuality.Preset = QualityPreset.High;
                Assert.IsTrue(runtime.Camera.allowHDR, "Changing back to High must re-enable the existing camera.");
                Assert.IsTrue(stage.Resize(2340, 1080), "An existing stage must recalculate its surface cap.");
                Assert.AreEqual(1280, stage.rt.width);
                runtime.Ui.DebugReset();
            }
            finally
            {
                travel?.Dispose();
                if (stage != null) Object.Destroy(stage.gameObject);
                if (hadQuality) PlayerPrefs.SetInt(PresentationQuality.QualityKey, quality);
                else PlayerPrefs.DeleteKey(PresentationQuality.QualityKey);
                if (hadFps) PlayerPrefs.SetInt(PresentationQuality.FrameRateKey, fps);
                else PlayerPrefs.DeleteKey(PresentationQuality.FrameRateKey);
                PlayerPrefs.Save();
                PresentationQuality.Initialize(FrontierSettings.I.targetFrameRate);
                Application.targetFrameRate = originalTarget;
                QualitySettings.vSyncCount = originalVsync;
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator FirstExpeditionShowsRealBuildCostsAndHarvestProgressAfterDeclinedAd()
        {
            new GameObject("FirstExpeditionBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var lumber = rt.Db.StructureOfKind(StructureKind.Lumber);
            var wood = rt.Db.FindResource("wood");
            var warehouse = rt.Db.StructureOfKind(StructureKind.Warehouse);
            rt.State.backpack.Clear();
            rt.Ui.DebugFirstSessionGuideShop(0);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("first-lumber-cost-label"));
            var place = rt.Ui.DebugRoot.Q<Button>("shop-place-" + lumber.id);
            Assert.IsFalse(place.enabledInHierarchy);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("find-resource-" + lumber.buildCost[0].resource.id));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("shop-shards-" + lumber.id));
            foreach (var cost in lumber.buildCost) rt.State.backpack.Set(cost.resource.id, cost.amount);
            rt.Ui.DebugFirstSessionGuideShop(0);
            place = rt.Ui.DebugRoot.Q<Button>("shop-place-" + lumber.id);
            Assert.IsTrue(place.enabledInHierarchy);
            Assert.IsTrue(place.Query<Label>().ToList().Exists(label => label.text == UiText.Get("guide.build.place")));

            rt.State.DebugPlace(lumber, 0);
            var consent = new ConsentService(new DeletionConsentStore());
            consent.SavePreferences(false, true, false);
            var ads = new GameplayAdsFixture();
            var unavailable = new UnavailableFrontierProvider();
            rt.Ui.DebugSetServices(new FrontierServices(consent, ads, unavailable, unavailable, unavailable,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable));
            Assert.IsTrue(rt.Ui.DebugGather(MinigameKind.Chop));
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 4, 5);
            deadline = Time.realtimeSinceStartup + 5f;
            while (rt.Ui.DebugRoot.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline) yield return null;
            var haul = rt.Ui.DebugRoot.Q("first-harvest-haul");
            Assert.IsNotNull(haul);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("first-harvest-warehouse-costs"));
            var resultPanel = rt.Ui.DebugRoot.Q("minigame-result");
            var resultContext = rt.Ui.DebugRoot.Q("minigame-result-context");
            var milestone = rt.Ui.DebugRoot.Q("minigame-result-milestone");
            var grade = resultPanel.Q<Label>(className: "fr-minigame-result-grade");
            var collect = rt.Ui.DebugRoot.Q<Button>("minigame-collect-resources");
            Assert.Less(resultPanel.IndexOf(resultContext), resultPanel.IndexOf(grade));
            Assert.Less(resultPanel.IndexOf(grade), resultPanel.IndexOf(milestone));
            Assert.Less(resultPanel.IndexOf(milestone), resultPanel.IndexOf(collect));
            int before = rt.State.Count(wood);
            Assert.AreEqual(0, before);
            var watch = rt.Ui.DebugRoot.Q<Button>("minigame-double-yield");
            Assert.IsNotNull(watch);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = watch; watch.SendEvent(submit); }
            Assert.AreEqual(1, ads.calls);
            int committed = rt.State.Count(wood);
            Assert.Greater(committed, 0);
            ads.pending.SetResult(ServiceResult<RewardedAdResult>.Failed("No fill"));
            yield return null;
            haul = rt.Ui.DebugRoot.Q("first-harvest-haul");
            Assert.IsTrue(haul.Query<Label>().ToList().Exists(label => label.text == UiText.Get("guide.haul.secured")));
            Assert.IsTrue(haul.Query<Label>().ToList().Exists(label => label.text == committed.ToString()));
            Assert.IsTrue(collect.enabledInHierarchy);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = collect; collect.SendEvent(submit); }
            yield return null;
            Assert.AreEqual(committed, rt.State.Count(wood), "A failed ad must not collect the base haul twice.");
            Assert.AreEqual(2, FirstSessionObjectives.CurrentStep(rt.State));
            var guideCosts = rt.Ui.DebugRoot.Q("first-session-guide-costs");
            Assert.IsTrue(guideCosts.Query<Label>().ToList().Exists(label => label.text ==
                rt.State.PlanetCount(wood) + "/" + warehouse.buildCost.First(cost => cost.resource == wood).amount));
            var action = rt.Ui.DebugRoot.Q<Button>("first-session-guide-action");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = action; action.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shop-structure-" + warehouse.id));
        }

        [UnityTest]
        public IEnumerator FirstHarvestProjectionMatchesNormalCollectionAndMissedRun()
        {
            new GameObject("FirstHarvestProjectionBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            var wood = rt.Db.FindResource("wood");
            rt.State.backpack.Clear();
            Assert.IsTrue(rt.Ui.DebugGather(MinigameKind.Chop));
            rt.Ui.DebugActiveGather.DebugComplete(0f, 0, 5);
            deadline = Time.realtimeSinceStartup + 5f;
            while (rt.Ui.DebugRoot.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(rt.Ui.DebugRoot.Q("minigame-result-context").Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("harvest.missed")));
            rt.Ui.DebugActiveGather.ContinueResult();
            Assert.AreEqual(1, FirstSessionObjectives.CurrentStep(rt.State));
            Assert.IsTrue(rt.Ui.DebugGather(MinigameKind.Chop));
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 4, 5);
            deadline = Time.realtimeSinceStartup + 5f;
            while (rt.Ui.DebugRoot.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline) yield return null;
            var haul = rt.Ui.DebugRoot.Q("first-harvest-haul");
            Assert.IsTrue(haul.Query<Label>().ToList().Exists(label => label.text == UiText.Get("guide.haul.collect")));
            int projected = int.Parse(haul.Query<Label>().ToList().First(label => int.TryParse(label.text, out _)).text);
            Assert.Greater(projected, 0);
            Assert.AreEqual(0, rt.State.Count(wood), "The preview must not grant inventory.");
            var warehouseCost = rt.Db.StructureOfKind(StructureKind.Warehouse).buildCost.First(cost => cost.resource == wood).amount;
            Assert.IsTrue(rt.Ui.DebugRoot.Q("first-harvest-warehouse-costs").Query<Label>().ToList()
                .Exists(label => label.text == projected + "/" + warehouseCost));
            rt.Ui.DebugActiveGather.ContinueResult();
            Assert.AreEqual(projected, rt.State.Count(wood));
            Assert.AreEqual(2, FirstSessionObjectives.CurrentStep(rt.State));
        }

        [UnityTest]
        public IEnumerator FirstHarvestProjectionIncludesOnlyEarnedAdBonus()
        {
            new GameObject("FirstHarvestBonusBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            var wood = rt.Db.FindResource("wood");
            rt.State.backpack.Clear();
            var consent = new ConsentService(new DeletionConsentStore());
            consent.SavePreferences(false, true, false);
            var ads = new GameplayAdsFixture();
            var unavailable = new UnavailableFrontierProvider();
            rt.Ui.DebugSetServices(new FrontierServices(consent, ads, unavailable, unavailable, unavailable,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable));
            Assert.IsTrue(rt.Ui.DebugGather(MinigameKind.Chop));
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 4, 5);
            deadline = Time.realtimeSinceStartup + 5f;
            while (rt.Ui.DebugRoot.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline) yield return null;
            var watch = rt.Ui.DebugRoot.Q<Button>("minigame-double-yield");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = watch; watch.SendEvent(submit); }
            int baseHaul = rt.State.Count(wood);
            Assert.Greater(baseHaul, 0);
            ads.pending.SetResult(ServiceResult<RewardedAdResult>.Success(new RewardedAdResult(true, "double-yield")));
            yield return null;
            Assert.AreEqual(baseHaul * 2, rt.State.Count(wood));
            var haul = rt.Ui.DebugRoot.Q("first-harvest-haul");
            Assert.IsTrue(haul.Query<Label>().ToList().Exists(label => label.text == (baseHaul * 2).ToString()));
            rt.Ui.DebugActiveGather.ContinueResult();
            Assert.AreEqual(baseHaul * 2, rt.State.Count(wood));
        }

        [UnityTest]
        public IEnumerator FirstHarvestReportsNoGainWhenCargoIsFullAndRespectsGuideSkip()
        {
            new GameObject("FirstHarvestFullBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            var wood = rt.Db.FindResource("wood");
            rt.State.backpack.Clear();
            rt.State.backpack.Set(wood.id, rt.State.backpack.StackSizeOf(wood.id) * rt.State.Slots);
            Assert.AreEqual(0, rt.State.FreeSpace(wood));
            Assert.IsTrue(rt.Ui.DebugGather(MinigameKind.Chop));
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 4, 5);
            deadline = Time.realtimeSinceStartup + 5f;
            while (rt.Ui.DebugRoot.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline) yield return null;
            var context = rt.Ui.DebugRoot.Q("minigame-result-context");
            Assert.IsNotNull(context);
            Assert.IsTrue(context.Query<Label>().ToList().Exists(label => label.text == "0"));
            Assert.IsTrue(context.Query<Label>().ToList().Exists(label => label.text == UiText.Get("harvest.backpack-full")));
            int before = rt.State.Count(wood);
            rt.Ui.DebugActiveGather.ContinueResult();
            Assert.AreEqual(before, rt.State.Count(wood));
            rt.State.DismissFirstSessionGuide();
            Assert.IsTrue(rt.Ui.DebugGather(MinigameKind.Chop));
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 4, 5);
            deadline = Time.realtimeSinceStartup + 5f;
            while (rt.Ui.DebugRoot.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline) yield return null;
            context = rt.Ui.DebugRoot.Q("minigame-result-context");
            Assert.IsNotNull(context, "Every harvest result should still explain the actual fitted cargo after the guide is skipped.");
            Assert.IsNotNull(context.Q("harvest-result-yield"));
            Assert.IsTrue(context.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("harvest.backpack-full")));
            Assert.IsNull(rt.Ui.DebugRoot.Q("minigame-result-milestone"),
                "Skipping the guide should remove only its Warehouse milestone.");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("minigame-collect-resources"));
        }

        [UnityTest]
        public IEnumerator FirstSessionCues_PointToLiveActions_AndRespectSkipAndAffordability()
        {
            new GameObject("GuideCueTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            yield return null;
            var guide = rt.Ui.DebugRoot.Q(className: "fr-guide-card");
            var cameraButton = rt.Ui.DebugRoot.Q<Button>("world-open-jobs");
            Assert.AreEqual(UiKit.Space.S16, guide.resolvedStyle.left, 1);
            Assert.AreEqual(UiKit.Space.S16, guide.resolvedStyle.right, 1);
            Assert.IsTrue(guide.worldBound.Overlaps(cameraButton.worldBound), "The full-width tutorial covers the crew button.");
            Assert.Greater(guide.parent.IndexOf(guide), cameraButton.parent.IndexOf(cameraButton));
            Assert.IsFalse(cameraButton.enabledInHierarchy, "A covered crew control must not accept keyboard input.");
            var guideSkip = rt.Ui.DebugRoot.Q<Button>("first-session-guide-skip");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = guideSkip; guideSkip.SendEvent(submit); }
            Assert.IsTrue(cameraButton.enabledInHierarchy);
            var lumber = rt.Db.StructureOfKind(StructureKind.Lumber);
            foreach (var cost in lumber.buildCost) rt.State.backpack.Set(cost.resource.id, cost.amount);
            rt.Ui.DebugFirstSessionGuideShop(0);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("first-session-cue-0"));
            Assert.IsTrue(rt.Ui.DebugRoot.Q("first-session-cue-0").Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("guide.build.title")));
            Assert.AreEqual(1, rt.Ui.DebugRoot.Query(className: "fr-guide-cue").ToList().Count);

            rt.Ui.DebugReset();
            rt.State.DebugPlace(lumber, 0);
            yield return null;
            rt.Ui.DebugFirstSessionGuideAction(1);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("first-session-cue-1"));

            rt.Ui.DebugReset();
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Refinery), 1);
            foreach (var resource in rt.Db.resources) rt.State.backpack.Set(resource.id, 100);
            yield return null;
            rt.Ui.DebugFirstSessionGuideAction(3);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("first-session-cue-3"));
            Assert.AreEqual(1, rt.Ui.DebugRoot.Query(className: "fr-guide-cue").ToList().Count);

            rt.Ui.DebugReset();
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Alarm), 2);
            yield return null;
            rt.Ui.DebugFirstSessionGuideAction(4);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("first-session-cue-4"));
            rt.State.backpack.Set(rt.Db.fuel.id, 0);
            rt.State.Notify();
            Assert.IsNull(rt.Ui.DebugRoot.Q("first-session-cue-4"), "Do not point at the disabled wave button.");

            rt.Ui.DebugFirstSessionGuideAction(6);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shop-structure-" + rt.Db.StructureOfKind(StructureKind.ResearchLab).id));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("first-session-cue-6"));
            rt.Ui.DebugReset();
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.ResearchLab), 3);
            rt.Ui.DebugFirstSessionGuideAction(6);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("lab-navigation"), "An existing lab opens technology in its popup.");
            rt.Ui.DebugFirstSessionGuideAction(7);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("ship-navigation"));

            rt.Ui.DebugReset();
            rt.State.DismissFirstSessionGuide();
            Assert.IsTrue(rt.Surface.SimulateTap(rt.State.StructureOfKind(rt.State.planet, StructureKind.Lumber)));
            Assert.IsNull(rt.Ui.DebugRoot.Q("first-session-cue-1"), "Skipping must remove contextual pointers too.");
            rt.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator WorldActionsUseCatalogCopyAndPreserveCraftAndWaveCosts()
        {
            new GameObject("WorldActionCopyBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Ui.DebugEmptyPack();
            rt.Ui.DebugReset();
            var lumber = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            var refinery = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Refinery), 1);
            var alarm = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Alarm), 2);
            yield return null;
            Assert.IsTrue(rt.Surface.SimulateTap(lumber));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("gather.title")));
            Assert.AreEqual(0, rt.State.SlotsUsed, "Opening a gatherer must not grant a harvest.");
            rt.Ui.DebugReset();

            RecipeSO recipe = null;
            foreach (var candidate in rt.Db.recipes)
                if (rt.State.RecipeAt(candidate, refinery) && rt.State.RecipeLockReason(candidate, refinery) == null)
                {
                    recipe = candidate;
                    break;
                }
            Assert.IsNotNull(recipe);
            foreach (var input in recipe.inputs) rt.State.backpack.Set(input.resource.id, input.amount);
            var expected = new Dictionary<ResourceSO, int>();
            foreach (var resource in rt.Db.resources) expected[resource] = rt.State.Count(resource);
            foreach (var input in recipe.inputs) expected[input.resource] -= input.amount;
            foreach (var output in recipe.outputs)
                expected[output.resource] += rt.State.OutputAmount(output, rt.State.StructureBonus(refinery));
            Assert.IsTrue(rt.Surface.SimulateTap(refinery));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("craft.recipes")));
            var craftButton = rt.Ui.DebugRoot.Query<Button>().ToList()
                .Find(button => button.text == UiText.Get("craft.make-batch", 1));
            Assert.IsNotNull(craftButton);
            Assert.IsTrue(craftButton.enabledInHierarchy);
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = craftButton;
                craftButton.SendEvent(submit);
            }
            foreach (var pair in expected) Assert.AreEqual(pair.Value, rt.State.Count(pair.Key), pair.Key.id);
            rt.Ui.DebugReset();

            rt.State.backpack.Set(rt.Db.fuel.id, 3);
            Assert.IsTrue(rt.Surface.SimulateTap(alarm));
            var callLabel = rt.Ui.DebugRoot.Query<Label>().ToList()
                .Find(label => label.text == UiText.Get("wave.call"));
            Assert.IsNotNull(callLabel);
            var callButton = callLabel.GetFirstAncestorOfType<Button>();
            Assert.IsNotNull(callButton);
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = callButton;
                callButton.SendEvent(submit);
            }
            Assert.IsTrue(rt.Defense.Active);
            Assert.AreEqual(0, rt.State.Count(rt.Db.fuel), "Calling the previewed wave must spend its three fuel once.");
            yield return null;
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("wave.tap-help")));
        }

        [UnityTest]
        public IEnumerator SpecialtyStructurePopupsUseCatalogWithoutGrantingResources()
        {
            new GameObject("SpecialtyStructureCopyBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var cases = new[]
            {
                (StructureKind.Terraformer, "structure.terraformer.subtitle"),
                (StructureKind.WarpGate, "structure.warp.subtitle"),
                (StructureKind.DysonCollector, "structure.dyson.subtitle"),
                (StructureKind.ResearchLab, "structure.lab.subtitle"),
                (StructureKind.ColonyHub, "structure.hub.subtitle"),
                (StructureKind.RadarTower, "structure.radar.subtitle"),
                (StructureKind.Hangar, "structure.hangar.subtitle"),
                (StructureKind.ShieldPylon, "structure.shield.subtitle"),
                (StructureKind.RepairBay, "structure.repair.subtitle"),
                (StructureKind.Gunner, "structure.turret.automatic"),
                (StructureKind.MissileSilo, "structure.turret.missile"),
                (StructureKind.TeslaCoil, "structure.turret.tesla")
            };
            for (int slot = 0; slot < cases.Length; slot++)
            {
                var structure = rt.State.DebugPlace(rt.Db.StructureOfKind(cases[slot].Item1), slot);
                Assert.IsNotNull(structure, cases[slot].Item1.ToString());
                yield return null;
                var before = new Dictionary<ResourceSO, int>();
                foreach (var resource in rt.Db.resources) before[resource] = rt.State.Count(resource);
                Assert.IsTrue(rt.Surface.SimulateTap(structure));
                Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                    .Exists(label => label.text == UiText.Get(cases[slot].Item2)), cases[slot].Item2);
                if (cases[slot].Item1 == StructureKind.ColonyHub)
                {
                    rt.State.DebugSetStructureLevel(structure, 10);
                    Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                        .Exists(label => label.text == UiText.Get("structure.hub.help", 45)));
                }
                foreach (var pair in before) Assert.AreEqual(pair.Value, rt.State.Count(pair.Key), pair.Key.id);
                rt.Ui.DebugReset();
            }
        }

        [UnityTest]
        public IEnumerator ConstructionAndUpgradeTimersCanBeFinishedFromStructureAndBuildCards()
        {
            new GameObject("DirectTimerFinishBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            Assert.IsTrue(rt.State.TryCreateCloudSaveSnapshot(out var snapshot, out var error), error);
            snapshot.wallet.RemoveAll(entry => entry.currency == "shards");
            snapshot.wallet.Add(new WalletEntry { currency = "shards", amount = 10000 });
            Assert.IsTrue(rt.State.TryRestoreCloudSave(snapshot, out error), error);
            var structure = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Refinery), 0);
            for (int surface = 0; surface < 2; surface++)
            {
                rt.State.DebugSetBuilderJob(structure, 600, surface == 0 ? 0 : 2);
                yield return null;
                if (surface == 0) rt.Ui.DebugTapStructure(structure);
                else rt.Ui.DebugShop(0);
                yield return null;
                string buttonName = "builder-finish-" + structure.planetId + "-" + structure.slot;
                var finish = rt.Ui.DebugRoot.Q<Button>(buttonName);
                Assert.IsNotNull(finish, "Finish must be available without navigating to Construction Jobs.");
                Assert.IsTrue(finish.enabledInHierarchy);
                int before = rt.State.ShardBalance;
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = finish; finish.SendEvent(submit); }
                Assert.AreEqual(before, rt.State.ShardBalance, "First tap only confirms.");
                Assert.IsTrue(rt.State.IsBuilderBusy(structure));
                Assert.IsTrue(rt.Ui.HandleBack(), "Closing cancels the confirmation.");
                if (surface == 0) rt.Ui.DebugTapStructure(structure);
                else rt.Ui.DebugShop(0);
                finish = rt.Ui.DebugRoot.Q<Button>(buttonName);
                Assert.IsTrue(finish.Query<Label>().ToList().Exists(label =>
                    label.text == UiText.Get("builders.finish-paid", rt.State.BuilderSkipCost(structure))));
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = finish; finish.SendEvent(submit); }
                finish = rt.Ui.DebugRoot.Q<Button>(buttonName);
                yield return new WaitForSecondsRealtime(1.1f);
                Assert.AreSame(finish, rt.Ui.DebugRoot.Q<Button>(buttonName), "Countdowns retain the live control.");
                int cost = rt.State.BuilderSkipCost(structure);
                Assert.Greater(cost, 0, "This fixture must exercise a paid finish.");
                bool discovered = rt.State.IsAtlasDiscovered("structure", structure.def.kind.ToString());
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = finish; finish.SendEvent(submit); }
                Assert.IsFalse(rt.State.IsBuilderBusy(structure));
                Assert.IsTrue(rt.State.IsOperational(structure));
                Assert.AreEqual(0, rt.State.BusyBuilderCount);
                Assert.AreEqual(before - cost + (discovered ? 0 : rt.Db.shardRules.data.atlasStructureShards),
                    rt.State.ShardBalance);
                Assert.IsNull(rt.Ui.DebugRoot.Q<Button>(buttonName));
                Assert.AreEqual(surface == 0 ? 1 : 2, structure.level);
                var persisted = SaveSerializer.Instance.DeserializeV2(File.ReadAllText(Path.Combine(saveDir, "frontier_save.json")));
                Assert.AreEqual(rt.State.ShardBalance, persisted.wallet.Find(w => w.currency == "shards").amount);
                rt.Ui.DebugReset();
            }
        }

        [UnityTest]
        public IEnumerator StructureTimerFinishDisablesWithoutShardsAndAfterNaturalCompletion()
        {
            new GameObject("UnavailableTimerFinishBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var structure = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Refinery), 0);
            rt.State.DebugSetBuilderJob(structure, 86400, 2);
            yield return null;
            rt.Ui.DebugTapStructure(structure);
            string buttonName = "builder-finish-" + structure.planetId + "-" + structure.slot;
            var finish = rt.Ui.DebugRoot.Q<Button>(buttonName);
            Assert.IsNotNull(finish, "Upgrading structures also expose their timer action.");
            Assert.Greater(rt.State.BuilderSkipCost(structure), rt.State.ShardBalance);
            Assert.IsFalse(finish.enabledInHierarchy);
            int before = rt.State.ShardBalance;
            rt.State.DebugSetBuilderJob(structure, 0);
            yield return new WaitForSecondsRealtime(1.1f);
            finish = rt.Ui.DebugRoot.Q<Button>(buttonName);
            Assert.IsTrue(finish == null || !finish.enabledInHierarchy);
            Assert.AreEqual(before, rt.State.ShardBalance);
        }

        [UnityTest]
        public IEnumerator CrewPanelConfirmsFreeFinishAndKeepsTimerControlsStable()
        {
            new GameObject("CrewPanelBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var definition = rt.Db.StructureOfKind(StructureKind.Refinery);
            int originalDuration = definition.Row(1).buildSeconds;
            try
            {
                definition.Row(1).buildSeconds = 20;
                foreach (var item in definition.buildCost) rt.State.backpack.Set(item.resource.id, item.amount);
                Assert.IsTrue(rt.State.Place(definition, 0));
                var structure = rt.State.StructureAt(rt.State.planet, 0);
                Assert.IsTrue(rt.State.IsBuilderBusy(structure));
                rt.Ui.DebugBuilders();
                Assert.IsNull(rt.Ui.DebugRoot.Q("construction-reward"),
                    "Do not offer an ad for a timer the player can already finish free.");
                string buttonName = "builder-finish-" + structure.planetId + "-" + structure.slot;
                var finish = rt.Ui.DebugRoot.Q<Button>(buttonName);
                Assert.IsNotNull(finish);
                Assert.IsTrue(finish.enabledInHierarchy);
                Assert.IsTrue(finish.Query<Label>().ToList().Exists(label => label.text == UiText.Get("builders.finish-free")));
                yield return new WaitForSecondsRealtime(1.1f);
                Assert.AreSame(finish, rt.Ui.DebugRoot.Q<Button>(buttonName),
                    "Timer refresh must not replace a control while a finger is on it.");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = finish;
                    finish.SendEvent(submit);
                }
                Assert.IsTrue(rt.State.IsBuilderBusy(structure), "The first press only confirms the price.");
                finish = rt.Ui.DebugRoot.Q<Button>(buttonName);
                Assert.IsTrue(finish.Query<Label>().ToList().Exists(label => label.text == UiText.Get("builders.confirm-free")));
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = finish;
                    finish.SendEvent(submit);
                }
                Assert.IsFalse(rt.State.IsBuilderBusy(structure));
                Assert.AreEqual(0, rt.State.BusyBuilderCount);
                Assert.IsNull(rt.Ui.DebugRoot.Q<Button>(buttonName));
                Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("builders.empty")));
                Assert.IsTrue(rt.Ui.HandleBack());
                Assert.IsNull(rt.Ui.DebugRoot.Q("builder-jobs"));
            }
            finally { definition.Row(1).buildSeconds = originalDuration; }
        }

        [UnityTest]
        public IEnumerator CrewRecruitmentRequiresConfirmationAndRefreshesToTheSharedCap()
        {
            new GameObject("CrewRecruitmentBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            Assert.IsTrue(rt.State.TryCreateCloudSaveSnapshot(out var snapshot, out var error), error);
            snapshot.player.researched.Add("field_engineering");
            snapshot.wallet.Add(new WalletEntry { currency = "shards", amount = 10000 });
            Assert.IsTrue(rt.State.TryRestoreCloudSave(snapshot, out error), error);
            Assert.AreEqual(2, rt.State.BuilderCount);
            rt.Ui.DebugBuilders();
            int balance = rt.State.ShardBalance;
            for (int expected = 3; expected <= 4; expected++)
            {
                int price = rt.State.NextBuilderPurchaseCost;
                var buy = rt.Ui.DebugRoot.Q<Button>("builder-recruit");
                Assert.IsNotNull(buy);
                Assert.IsTrue(buy.enabledInHierarchy);
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = buy;
                    buy.SendEvent(submit);
                }
                Assert.AreEqual(expected - 1, rt.State.BuilderCount);
                Assert.AreEqual(balance, rt.State.ShardBalance);
                buy = rt.Ui.DebugRoot.Q<Button>("builder-recruit");
                Assert.IsTrue(buy.Query<Label>().ToList()
                    .Exists(label => label.text == UiText.Get("builders.recruit-confirm", price)));
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = buy;
                    buy.SendEvent(submit);
                }
                balance -= price;
                Assert.AreEqual(expected, rt.State.BuilderCount);
                Assert.AreEqual(balance, rt.State.ShardBalance);
                yield return null;
            }
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("builder-recruit"));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("builders.cap-reached")));
        }

        [UnityTest]
        public IEnumerator EmptyBackpack_OffersBuildOrLiveHarvest_WithoutGrantingResources()
        {
            new GameObject("EmptyPackTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            rt.Ui.DebugEmptyPack();
            var empty = rt.Ui.DebugRoot.Q<Button>("empty-pack-action");
            Assert.IsNotNull(empty);
            Assert.IsTrue(empty.enabledSelf);
            Assert.AreEqual(0, rt.State.SlotsUsed);
            rt.Ui.DebugEmptyPackAction();
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shop-structure-" + rt.Db.StructureOfKind(StructureKind.Lumber).id),
                "No gatherer should lead to its building shop.");
            Assert.AreEqual(0, rt.State.SlotsUsed);

            rt.Ui.DebugReset();
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            yield return null;
            rt.Ui.DebugEmptyPack();
            rt.Ui.DebugEmptyPackAction();
            Assert.IsNotNull(rt.Ui.DebugRoot.Q(className: "fr-popup"), "An operational local gatherer should open directly.");
            Assert.AreEqual(0, rt.State.SlotsUsed, "Navigation must not grant an unearned harvest.");
            rt.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator EmptyStorageAndRelay_ExplainTheNextLocalAction()
        {
            new GameObject("EmptyLogisticsTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            rt.Ui.DebugEmptyPack();
            rt.Ui.DebugReset();
            var warehouse = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Warehouse), 0);
            yield return null;
            Assert.IsTrue(rt.Surface.SimulateTap(warehouse));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("empty-storage-hint"));
            Assert.AreEqual(UiText.Get("storage.empty.both"), rt.Ui.DebugRoot.Q<Label>("empty-storage-hint").text);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("empty-storage-action"));
            var filter = rt.Ui.DebugRoot.Q<DropdownField>();
            Assert.AreEqual(UiText.Get("storage.filter.all"), filter.choices[0]);
            Assert.AreEqual(6, filter.choices.Count);
            rt.Ui.DebugReset();
            var relay = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Satellite), 1);
            yield return null;
            Assert.IsTrue(rt.Surface.SimulateTap(relay));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("empty-relay-action"));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("relay.empty")));
            Assert.AreEqual(0, rt.State.SlotsUsed);
            rt.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator StorageQuickActionsPreserveResourcesAndUseCatalogMessages()
        {
            new GameObject("StorageCopyTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Ui.DebugEmptyPack();
            rt.Ui.DebugReset();
            var wood = rt.Db.FindResource("wood");
            rt.State.backpack.Set(wood.id, 20);
            var warehouse = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Warehouse), 0);
            yield return null;
            Assert.IsTrue(rt.Surface.SimulateTap(warehouse));

            void SubmitAction(string key)
            {
                var label = rt.Ui.DebugRoot.Query<Label>().ToList().Find(item => item.text == UiText.Get(key));
                Assert.IsNotNull(label, key);
                var button = label.GetFirstAncestorOfType<Button>();
                Assert.IsNotNull(button, key);
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = button;
                    button.SendEvent(submit);
                }
            }

            SubmitAction("storage.quick-store");
            Assert.AreEqual(0, rt.State.Count(wood));
            Assert.AreEqual(20, rt.State.StorageFor(warehouse).slots[0].count);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("storage.quick-stored", 20)));
            SubmitAction("storage.quick-withdraw");
            Assert.AreEqual(20, rt.State.Count(wood));
            Assert.AreEqual(0, rt.State.StorageFor(warehouse).slots[0].count);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("storage.quick-withdrew", 20)));
            SubmitAction("storage.quick-withdraw");
            Assert.AreEqual(20, rt.State.Count(wood));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("storage.quick-withdraw-empty")));
            rt.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator Map_UsesLatestSelection_RevalidatesFuel_AndSearchesFarCoordinates()
        {
            new GameObject("MapTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            long originalFuel = rt.State.FuelOnBoard.Energy;
            int originalShards = rt.State.ShardBalance;
            string originalPlanet = rt.State.planet.Id;
            rt.Ui.DebugMap(rt.State.universe.Get("nyx"), 1);
            yield return null;
            var target = rt.State.universe.Get("glacia");
            rt.Ui.DebugMap(target, 12);
            deadline = Time.realtimeSinceStartup + 15;
            while ((rt.Ui.DebugMapPreview == null || rt.Ui.DebugMapSystemCount == 0) && Time.realtimeSinceStartup < deadline) yield return null;
            var preview = rt.Ui.DebugMapPreview;
            Assert.IsNotNull(preview, "the worker never delivered the latest route");
            Assert.AreEqual(target.Id, preview.toPlanetId, "a stale Nyx result must not overwrite Glacia");
            Assert.IsTrue(preview.intraSystem);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("map.price.manual",
                    (long)preview.totalFuel * GameState.GallonsPerEnergy, originalFuel * GameState.GallonsPerEnergy, preview.totalSeconds)));
            Assert.AreEqual(UiText.Get("map.pin"), rt.Ui.DebugRoot.Q<Toggle>("map-pin-toggle").label);
            yield return null;
            var travel = rt.Ui.DebugRoot.Q<Button>("map-travel-action");
            var details = travel.parent.Q<ScrollView>(className: "fr-map-details");
            Assert.AreSame(travel, travel.parent.ElementAt(travel.parent.childCount - 1), "Travel is the card footer.");
            Assert.IsNull(travel.GetFirstAncestorOfType<ScrollView>(), "Travel must not scroll with the details.");
            Assert.LessOrEqual(details.worldBound.yMax, travel.worldBound.yMin + 1);
            Assert.Greater(details.contentViewport.resolvedStyle.height, 0);
            float footerY = travel.worldBound.y;
            details.scrollOffset = new Vector2(0, 10000);
            yield return null;
            Assert.AreEqual(footerY, travel.worldBound.y, 1, "Scrolling leaves the route action pinned.");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Toggle>().ToList()
                .Exists(toggle => toggle.label == UiText.Get("map.autopilot.help")));
            int manualPrice = preview.totalFuel;
            rt.Ui.DebugMapAutopilot();
            deadline = Time.realtimeSinceStartup + 10;
            while (rt.Ui.DebugMapPreview == null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.Greater(rt.Ui.DebugMapPreview.totalFuel, manualPrice);
            Assert.AreEqual(12, rt.Ui.DebugMapPreview.totalSeconds);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("map.price.autopilot",
                    (long)rt.Ui.DebugMapPreview.totalFuel * GameState.GallonsPerEnergy,
                    originalFuel * GameState.GallonsPerEnergy, rt.Ui.DebugMapPreview.totalSeconds)));
            Assert.AreEqual(originalFuel, rt.State.FuelOnBoard.Energy);
            Assert.AreEqual(originalShards, rt.State.ShardBalance);
            Assert.AreEqual(originalPlanet, rt.State.planet.Id, "Previewing a destination cannot travel there.");
            rt.State.backpack.Set(rt.Db.fuel.id, 0);
            rt.State.Notify();
            deadline = Time.realtimeSinceStartup + 10;
            while (rt.Ui.DebugMapPreview == null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(rt.Ui.DebugMapPreview.Has(RouteReasons.NotEnoughFuel));
            rt.Ui.DebugMapSearch("");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("map.search.empty")));
            rt.Ui.DebugMapSearch("12000,-3000");
            Assert.AreNotEqual(12000, rt.Ui.DebugMapCenterX, "Coordinates outside scanned space must be clamped.");
            double clampedCenter = rt.Ui.DebugMapCenterX;
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("map.search.outside")));
            rt.Ui.DebugMapSearch("not-a-known-system-or-world");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("map.search.not-found")));
            Assert.AreEqual(clampedCenter, rt.Ui.DebugMapCenterX, 0.001, "Failed searches cannot move the map.");
            rt.Ui.DebugReset();
            yield return null;
        }

        [UnityTest]
        public IEnumerator Map_OffersRecoveryActionsForFuelAndShipBlockersWithoutChangingPlayerSave()
        {
            new GameObject("MapRecoveryBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;

            var target = rt.State.universe.AuthoredPlanets.FirstOrDefault(planet => planet.Id != rt.State.planet.Id);
            Assert.IsNotNull(target, "An alternate authored world is needed for the map preview.");
            Assert.IsTrue(rt.State.TryCreateCloudSaveSnapshot(out var before, out string saveError), saveError);
            string playerBefore = JsonUtility.ToJson(before.player);
            string networkBefore = JsonUtility.ToJson(before.network);
            string originalPlanet = rt.State.planet.Id;
            long originalFuel = rt.State.FuelOnBoard.Energy;
            int originalFuelItems = rt.State.backpack.Count(rt.Db.fuel.id);
            int originalShards = rt.State.ShardBalance;

            rt.Ui.DebugMap(target, 12);
            var cargoNote = rt.Ui.DebugRoot.Q<Label>("map-departure-cargo-note");
            Assert.IsNotNull(cargoNote);
            Assert.AreEqual(UiText.Get("map.departure.cargo-note"), cargoNote.text);
            if (rt.Ui.DebugMapSurveyed(target))
            {
                var destinationResources = rt.Ui.DebugRoot.Q("map-destination-resource-preview");
                Assert.IsNotNull(destinationResources);
                Assert.IsTrue(destinationResources.Query<Label>().ToList()
                    .Exists(label => label.text == UiText.Get("map.destination.resources")));
                Assert.IsTrue(destinationResources.Query<VisualElement>().ToList()
                    .Exists(element => element.name.StartsWith("map-destination-resource-") &&
                        element.name != "map-destination-resource-preview"),
                    "A surveyed destination should preview its gatherable deposits.");
            }
            else
                Assert.IsNotNull(rt.Ui.DebugRoot.Q<Label>("map-destination-resource-unknown"));
            rt.Ui.DebugMapRouteBlocker(RouteReasons.NotEnoughFuel);
            var fuelRecovery = rt.Ui.DebugRoot.Q<Button>("map-route-recovery-action");
            Assert.IsNotNull(fuelRecovery);
            Assert.IsTrue(fuelRecovery.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("map.action.find-fuel")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = fuelRecovery; fuelRecovery.SendEvent(submit); }
            yield return null;
            Assert.AreEqual(originalPlanet, rt.State.planet.Id);
            Assert.AreEqual(originalFuel, rt.State.FuelOnBoard.Energy);
            Assert.AreEqual(originalFuelItems, rt.State.backpack.Count(rt.Db.fuel.id));
            Assert.AreEqual(originalShards, rt.State.ShardBalance);

            rt.Ui.DebugMap(target, 12);
            rt.Ui.DebugMapRouteBlocker(RouteReasons.Hazard | RouteReasons.NotEnoughFuel);
            var shipRecovery = rt.Ui.DebugRoot.Q<Button>("map-route-recovery-action");
            Assert.IsNotNull(shipRecovery);
            Assert.IsTrue(shipRecovery.Query<Label>().ToList()
                .Exists(label => label.text == UiText.Get("map.action.ship-systems")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = shipRecovery; shipRecovery.SendEvent(submit); }
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("upgrade-hull_cold"));

            Assert.IsTrue(rt.State.TryCreateCloudSaveSnapshot(out var after, out saveError), saveError);
            Assert.AreEqual(playerBefore, JsonUtility.ToJson(after.player), "Map recovery actions must not change saved player state.");
            Assert.AreEqual(networkBefore, JsonUtility.ToJson(after.network), "Map recovery actions must not change saved route links.");
            rt.Ui.DebugReset();
            yield return null;
        }

        [UnityTest]
        public IEnumerator PlanetNetwork_PreviewsFreeTravel_SkipsFlight_AndReplaysASkippableFinaleWithoutReset()
        {
            new GameObject("PlanetNetworkBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            Assert.IsTrue(rt.State.TryCreateCloudSaveSnapshot(out var save, out string error), error);
            var target = rt.State.universe.Get("glacia");
            save.network.links.Add(new PlanetLink { fromPlanetId = rt.State.planet.Id, toPlanetId = target.Id });
            save.player.upgrades.Add(new IdLevel { id = "hull_cold", level = 3 });
            Assert.IsTrue(rt.State.TryRestoreCloudSave(save, out error), error);
            rt.Ui.DebugFuelTanks();
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("fuel-open-upgrades"));
            rt.Ui.DebugMap(target, 12);
            deadline = Time.realtimeSinceStartup + 10;
            while (rt.Ui.DebugMapPreview == null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsNotNull(rt.Ui.DebugMapPreview);
            Assert.IsTrue(rt.Ui.DebugMapPreview.instant);
            Assert.IsTrue(rt.Ui.DebugMapPreview.reachable);
            Assert.AreEqual(0, rt.Ui.DebugMapPreview.totalFuel);
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("network.route.free")));
            Assert.IsFalse(rt.Ui.DebugRoot.Query<Toggle>().ToList().Exists(t => t.label == UiText.Get("map.autopilot.help")),
                "Free gate travel cannot show an irrelevant fuel-multiplier control.");
            long fuel = rt.State.FuelGallons;
            rt.Ui.DebugStartTravel(target, true);
            Assert.AreEqual(target.Id, rt.State.planet.Id, "Linked arrival is durable immediately, before its presentation.");
            Assert.IsNull(rt.State.PendingTravel);
            deadline = Time.realtimeSinceStartup + 8;
            while (rt.Ui.DebugBusy && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsFalse(rt.Ui.DebugBusy);
            Assert.IsFalse(rt.Ui.IsTravelling);
            Assert.IsNull(rt.Ui.DebugRoot.Q("hyperspace-hud"));
            Assert.AreEqual(fuel, rt.State.FuelGallons);
            Assert.IsTrue(rt.State.TryCreateCloudSaveSnapshot(out save, out error), error);
            save.network.completed = true;
            save.network.archivePlanetId = target.Id;
            Assert.IsTrue(rt.State.TryRestoreCloudSave(save, out error), error);
            ulong seed = rt.State.universe.Seed;
            rt.Ui.DebugNetworkFinale();
            yield return null;
            var skip = rt.Ui.DebugRoot.Q<Button>("network-finale-skip");
            Assert.IsNotNull(skip);
            Assert.AreEqual(DisplayStyle.None, rt.Ui.DebugRoot.Q(className: "fr-topbar").parent.resolvedStyle.display);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = skip; skip.SendEvent(submit); }
            yield return null;
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("network-finale-explore"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("network-finale-prestige"));
            Assert.IsTrue(rt.Ui.HandleBack());
            yield return null;
            Assert.IsNull(rt.Ui.DebugRoot.Q("network-finale"));
            Assert.IsFalse(rt.Ui.DebugBusy);
            Assert.IsTrue(rt.State.NetworkComplete);
            Assert.AreEqual(seed, rt.State.universe.Seed, "Watching/skipping the ending cannot trigger prestige.");
            Assert.AreEqual(fuel, rt.State.FuelGallons);
        }

        [UnityTest]
        public IEnumerator ReturnSummaryRendersAndDismissesWithoutChangingStoredOutput()
        {
            new GameObject("ReturnSummaryBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            int before = rt.State.Count(rt.Db.FindResource("wood"));
            rt.State.ReturnItems.Add(new SessionReturnItem { planetId = rt.State.planet.Id, slot = 0 });
            rt.State.ReturnItems.Add(new SessionReturnItem { planetId = rt.State.planet.Id, slot = 1,
                resourceId = "wood", amount = 24 });
            rt.Ui.DebugProject();
            yield return null;
            var dismiss = rt.Ui.DebugRoot.Q<Button>("project-dismiss-summary");
            Assert.IsNotNull(dismiss);
            Assert.AreEqual(UiText.Get("project.dismiss-summary"), dismiss.Q<Label>(className: "fr-btn-label").text);
            foreach (var label in rt.Ui.DebugRoot.Q(className: "fr-project-body").Query<Label>(className: "fr-small").ToList())
                Assert.AreEqual(WhiteSpace.Normal, label.resolvedStyle.whiteSpace, "Return text must wrap rather than clip.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = dismiss; dismiss.SendEvent(submit); }
            yield return null;
            Assert.IsNull(rt.Ui.DebugRoot.Q("project-dismiss-summary"));
            Assert.AreEqual(before, rt.State.Count(rt.Db.FindResource("wood")));
            Assert.AreEqual(2, rt.State.ReturnItems.Count, "Dismissal hides the report; it never grants or consumes stored output.");
        }

        [UnityTest]
        public IEnumerator ConstructionAdsRequireFlagsAndPreserveTheNormalActionOnNoFill()
        {
            new GameObject("RewardBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var consent = new ConsentService(new DeletionConsentStore());
            consent.SavePreferences(false, true, false);
            var ads = new GameplayAdsFixture();
            var unavailable = new UnavailableFrontierProvider();
            rt.Ui.DebugSetServices(new FrontierServices(consent, ads, unavailable, unavailable, unavailable,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable));
            var rules = ScriptableObject.CreateInstance<GameplayRewardRules>();
            try
            {
                var job = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Warehouse), 0);
                rt.State.DebugSetBuilderJob(job, 120);
                rt.Ui.DebugGameplayRewardRules(rules);
                rt.Ui.DebugBuilders();
                Assert.IsNull(rt.Ui.DebugRoot.Q("construction-reward"));
                rules.constructionEnabled = true; rules.constructionSeconds = 60;
                rt.Ui.DebugBuilders();
                var watch = rt.Ui.DebugRoot.Q<Button>("construction-reward");
                Assert.IsNotNull(watch);
                Assert.IsTrue(watch.Query<Label>().ToList().Exists(label => label.text ==
                    UiText.Get("reward.construction", UiText.Get("duration.minutes-seconds", 1, 0))));
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = watch; watch.SendEvent(submit); }
                Assert.AreEqual(1, ads.calls);
                Assert.IsFalse(watch.enabledSelf);
                ads.pending.SetResult(ServiceResult<RewardedAdResult>.Failed("No fill"));
                yield return null;
                Assert.AreEqual("cancelled", rt.State.GameplayReward.state);
                Assert.Greater(rt.State.BuilderJobSecondsRemaining(job), 100);
                Assert.IsNotNull(rt.Ui.DebugRoot.Q("builder-finish-" + job.planetId + "-" + job.slot));
            }
            finally { Object.Destroy(rules); }
        }

        [UnityTest]
        public IEnumerator DevelopmentRewardOffersAreOptionalAndPreviewableBeforeCollection()
        {
            new GameObject("VisibleRewardOffersBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            Assert.IsTrue(Resources.Load<GameplayRewardRules>("Frontier/GameplayRewardRules").harvestEnabled);
            rt.State.DismissFirstSessionGuide();
            rt.Ui.DebugReset();
            yield return null;
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("world-view-toggle"));
            var jobs = rt.Ui.DebugRoot.Q<Button>("world-open-jobs");
            Assert.AreEqual(UIRoot.HudTopInset + UiKit.Space.S16, jobs.resolvedStyle.top, 1);
            Assert.AreEqual(Resources.Load<VectorImage>("Frontier/Icons/builders"),
                jobs.Q(className: "fr-icon").resolvedStyle.backgroundImage.vectorImage);
            var wallet = rt.Ui.DebugRoot.Q<Button>("hud-open-shards");
            Assert.IsNotNull(wallet);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = wallet; wallet.SendEvent(submit); }
            var watch = rt.Ui.DebugRoot.Q<Button>("shards-watch-ad");
            Assert.IsNotNull(watch, "Unavailable playback must not hide the offer.");
            Assert.IsTrue(watch.enabledInHierarchy);
            int shards = rt.State.ShardBalance;
            Assert.IsNull(rt.State.GameplayReward);

            var refinery = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Refinery), 0);
            rt.State.DebugSetBuilderJob(refinery, 600);
            yield return null;
            rt.Ui.DebugTapStructure(refinery);
            watch = rt.Ui.DebugRoot.Q<Button>("construction-reward");
            Assert.IsNotNull(watch, "Construction ads belong beside the timer, not only in the crew page.");
            Assert.IsTrue(watch.enabledInHierarchy);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("builder-finish-" + refinery.planetId + "-" + refinery.slot));
            Assert.IsNull(rt.Ui.DebugRoot.Q("structure-open-jobs"));
            int remaining = rt.State.BuilderJobSecondsRemaining(refinery);
            Assert.Greater(remaining, 590);
            Assert.AreEqual(shards, rt.State.ShardBalance);
            rt.Ui.DebugGather(MinigameKind.Chop);
            rt.Ui.DebugActiveGather.DebugComplete(0.8f, 1, 1);
            deadline = Time.realtimeSinceStartup + 5;
            while (rt.Ui.DebugRoot.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline) yield return null;
            watch = rt.Ui.DebugRoot.Q<Button>("minigame-double-yield");
            Assert.IsNotNull(watch, "The first harvest should expose the optional bonus, including in Editor.");
            Assert.IsTrue(watch.enabledInHierarchy);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("minigame-collect-resources"));
            Assert.IsNull(rt.State.GameplayReward);
            Assert.AreEqual(shards, rt.State.ShardBalance);
        }

        [UnityTest]
        public IEnumerator BuildAndResearchCardsShowActualModelsWithSmallerUnlockPreviews()
        {
            new GameObject("StructurePreviewsBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            foreach (var definition in rt.Db.structures.Where(item => item != null))
            {
                var texture = Resources.Load<Texture2D>("Frontier/StructureThumbnails/" + definition.id);
                Assert.IsNotNull(texture, definition.id + " must have an actual model picture.");
                Assert.AreEqual(256, texture.width);
                Assert.AreEqual(256, texture.height);
            }
            float buildWidth = 0f;
            for (int tab = 0; tab < 4; tab++)
            {
                rt.Ui.DebugShop(tab);
                yield return null;
                var cards = rt.Ui.DebugRoot.Query<VisualElement>().ToList()
                    .Where(element => element.name != null && element.name.StartsWith("shop-structure-")).ToList();
                Assert.Greater(cards.Count, 0);
                foreach (var card in cards)
                {
                    string id = card.name.Substring("shop-structure-".Length);
                    var image = card.Q<Image>("structure-preview-" + id);
                    Assert.IsNotNull(image, id);
                    Assert.AreSame(Resources.Load<Texture2D>("Frontier/StructureThumbnails/" + id), image.image);
                    Assert.AreEqual(PickingMode.Ignore, image.pickingMode);
                    Assert.Greater(image.resolvedStyle.width, 0f);
                    var track = card.Q<Button>("track-build-" + id);
                    var count = card.Q<Label>("shop-count-" + id);
                    Assert.IsNotNull(track, "Every Build card keeps its tracking star at top right.");
                    var lockOverlay = card.Q("shop-research-lock");
                    Assert.AreEqual(lockOverlay == null ? card[0] : card, track.parent);
                    var content = lockOverlay == null ? card : card[0];
                    Assert.AreEqual(content[content.childCount - 2], count, "Build count sits just above the purchase row.");
                    Assert.AreEqual(Align.FlexEnd, count.resolvedStyle.alignSelf);
                    Assert.Less(track.worldBound.yMin, count.worldBound.yMin);
                    var place = card.Q<Button>("shop-place-" + id);
                    var shardBuy = card.Q<Button>("shop-shards-" + id);
                    Assert.IsNotNull(place, "All Build cards expose their normal purchase action.");
                    Assert.IsNotNull(shardBuy, "All Build cards expose their shard purchase action.");
                    Assert.AreSame(place.parent, shardBuy.parent, "Both purchase options stay on the same row.");
                    Assert.LessOrEqual(count.worldBound.yMax, place.worldBound.yMin + 1f,
                        "The right-aligned count belongs above Place/shards, not below them.");
                    var definition = rt.Db.FindStructure(id);
                    if (rt.State.AtLimit(rt.State.planet, definition) || !rt.State.CanBuildHere(definition))
                    {
                        Assert.IsFalse(place.enabledInHierarchy, "Visible actions cannot bypass a build gate.");
                        Assert.IsFalse(shardBuy.enabledInHierarchy, "Shards cannot bypass a build gate.");
                    }
                    buildWidth = image.resolvedStyle.width;
                }
            }
            rt.State.DebugSetLevel(10);
            rt.Ui.DebugResearch();
            yield return null;
            int structureUnlocks = 0, recipeUnlocks = 0;
            foreach (var node in rt.Db.research.Where(item => item != null && !rt.State.IsResearched(item.data.id)))
            {
                var card = rt.Ui.DebugRoot.Q("research-" + node.data.id);
                Assert.IsNotNull(card);
                foreach (string unlock in node.data.unlocks)
                {
                    if (unlock.StartsWith("structure:"))
                    {
                        string id = unlock.Substring("structure:".Length);
                        var image = card.Q<Image>("structure-preview-" + id);
                        Assert.IsNotNull(image, node.data.id + " previews " + id);
                        Assert.AreSame(Resources.Load<Texture2D>("Frontier/StructureThumbnails/" + id), image.image);
                        Assert.Less(image.resolvedStyle.width, buildWidth, "Research previews must be smaller than Build.");
                        structureUnlocks++;
                    }
                    if (unlock.StartsWith("recipe:"))
                    {
                        Assert.IsNotNull(card.Q(className: "fr-unlock-icon"), "Recipe unlocks show their output glyphs.");
                        recipeUnlocks++;
                    }
                }
            }
            Assert.Greater(structureUnlocks, 0);
            Assert.Greater(recipeUnlocks, 0);
        }

        [UnityTest]
        public IEnumerator BuildShopSortsUnlockedCardsFirstAndResearchLocksLinkToTheRequiredNode()
        {
            new GameObject("ShopResearchLocksBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.State.DebugSetLevel(1);
            Button shortcut = null;
            string prerequisite = null;
            int overlays = 0;
            for (int tab = 0; tab < 4; tab++)
            {
                rt.Ui.DebugShop(tab);
                yield return null;
                bool sawLocked = false;
                foreach (var card in rt.Ui.DebugRoot.Query<VisualElement>().ToList()
                    .Where(element => element.name != null && element.name.StartsWith("shop-structure-")))
                {
                    string id = card.name.Substring("shop-structure-".Length);
                    var definition = rt.Db.FindStructure(id);
                    bool locked = rt.State.BuildLockReason(definition) != null;
                    if (locked) sawLocked = true;
                    else Assert.IsFalse(sawLocked, "Unlocked structures must precede locked structures in every category.");
                    var overlay = card.Q("shop-research-lock");
                    bool needsResearch = !string.IsNullOrEmpty(definition.unlockResearch) &&
                        !rt.State.IsResearched(definition.unlockResearch);
                    Assert.AreEqual(needsResearch, overlay != null, id);
                    if (!needsResearch) continue;
                    overlays++;
                    Assert.IsNotNull(overlay.Q(className: "fr-icon"));
                    Assert.IsFalse(card.Q<Button>("shop-place-" + id).enabledInHierarchy);
                    Assert.IsFalse(card.Q<Button>("shop-shards-" + id).enabledInHierarchy);
                    Assert.IsTrue(card.Q<Button>("track-build-" + id).enabledInHierarchy);
                    shortcut = overlay.Q<Button>("shop-required-research-" + id);
                    prerequisite = definition.unlockResearch;
                    Assert.IsTrue(shortcut.enabledInHierarchy);
                }
            }
            Assert.Greater(overlays, 0);
            Assert.IsNotNull(shortcut);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = shortcut; shortcut.SendEvent(submit); }
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("research-" + prerequisite), "The shortcut opens the actual required research.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("shop-research-lock"));
        }

        [UnityTest]
        public IEnumerator ResearchLabContainsWorkingTechToolsAndLabTabs()
        {
            new GameObject("InlineLabBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var lab = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.ResearchLab), 0);
            rt.State.DebugSetStructureLevel(lab, 10);
            rt.State.DebugSetLevel(10);
            foreach (var resource in rt.Db.resources) rt.State.backpack.Set(resource.id, 100000);
            yield return null;
            rt.Ui.DebugTapStructure(lab);
            var nav = rt.Ui.DebugRoot.Q("lab-navigation");
            Assert.IsNotNull(nav);
            Assert.IsNull(rt.Ui.DebugRoot.Q("research-navigation"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q(className: "fr-popup"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Image>(className: "fr-structure-preview-small"),
                "The local lab uses the same compact unlock pictures as the Research dock.");
            var filter = rt.Ui.DebugRoot.Q<DropdownField>();
            Assert.IsNotNull(filter);
            if (filter.choices.Count > 1)
            {
                filter.index = 1;
                Assert.AreEqual(1, rt.Ui.DebugRoot.Q<DropdownField>().index, "Branch filters refresh the lab popup.");
                rt.Ui.DebugRoot.Q<DropdownField>().index = 0;
            }
            var node = rt.Db.research.First(n => n != null && rt.State.CanResearch(n));
            var card = rt.Ui.DebugRoot.Q("research-" + node.data.id);
            Assert.IsFalse(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label =>
                label.text != null && label.text.Contains("Structure:")), "Unlock copy must not expose catalog identifiers.");
            var research = card.Query<Button>().ToList().First(b =>
                b.Query<Label>().ToList().Exists(l => l.text == UiText.Get("research.buy")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = research; research.SendEvent(submit); }
            Assert.IsTrue(rt.State.IsResearched(node.data.id));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("lab-navigation"));
            nav = rt.Ui.DebugRoot.Q("lab-navigation");
            var tools = nav.Query<FrontierTab>().ToList()[1];
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = tools; tools.SendEvent(submit); }
            var ladder = rt.Db.toolLadders.First(l => rt.State.ToolTierLockReason(l) == null);
            int tier = rt.State.ToolTier(ladder);
            var toolCard = rt.Ui.DebugRoot.Q("tool-" + ladder.data.id);
            var upgrade = toolCard.Query<Button>().ToList().First(b =>
                b.Query<Label>().ToList().Exists(l => l.text == UiText.Get("tools.upgrade")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = upgrade; upgrade.SendEvent(submit); }
            Assert.AreEqual(tier + 1, rt.State.ToolTier(ladder));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("lab-navigation"));
            nav = rt.Ui.DebugRoot.Q("lab-navigation");
            var labTab = nav.Query<FrontierTab>().ToList()[2];
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = labTab; labTab.SendEvent(submit); }
            Assert.IsNull(rt.Ui.DebugRoot.Q<DropdownField>());
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("lab-navigation"));
            Assert.IsNull(rt.Ui.DebugRoot.Q("ship-navigation"));
        }

        sealed class GameplayAdsFixture : IAdsService, IRewardedAdAvailability
        {
            public bool IsConfigured { get { return true; } }
            public int calls;
            public string unavailable;
            public ServiceResult RewardedAvailability(string placement)
            {
                return unavailable == null ? ServiceResult.Success() : ServiceResult.InvalidRequest(unavailable);
            }
            public TaskCompletionSource<ServiceResult<RewardedAdResult>> pending = new TaskCompletionSource<ServiceResult<RewardedAdResult>>();
            public Task<ServiceResult> InitializeAsync() { return Task.FromResult(ServiceResult.Success()); }
            public Task<ServiceResult<RewardedAdResult>> ShowRewardedAsync(string placement) { calls++; return pending.Task; }
        }

        [UnityTest]
        public IEnumerator CooldownOffersRemainVisibleAndReenableWithoutReopening()
        {
            new GameObject("AdCooldownVisibilityBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var consent = new ConsentService(new DeletionConsentStore());
            consent.SavePreferences(false, true, false);
            var ads = new GameplayAdsFixture { unavailable = "Cooldown fixture" };
            var unavailable = new UnavailableFrontierProvider();
            rt.Ui.DebugSetServices(new FrontierServices(consent, ads, unavailable, unavailable, unavailable,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable));
            rt.Ui.DebugMenu("shards");
            var watch = rt.Ui.DebugRoot.Q<Button>("shards-watch-ad");
            Assert.IsNotNull(watch);
            Assert.IsFalse(watch.enabledInHierarchy);
            Assert.AreEqual("Cooldown fixture", rt.Ui.DebugRoot.Q<Label>("free-shards-ad-status").text);
            ads.unavailable = null;
            yield return new WaitForSecondsRealtime(1.1f);
            Assert.AreSame(watch, rt.Ui.DebugRoot.Q<Button>("shards-watch-ad"));
            Assert.IsTrue(watch.enabledInHierarchy);
            Assert.AreEqual(0, ads.calls);
            Assert.IsNull(rt.State.GameplayReward);
        }

        [UnityTest]
        public IEnumerator RewardedOffersAskForConsentAndNeverRequestAdsOnDismissal()
        {
            new GameObject("RewardConsentBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var consent = new ConsentService(new DeletionConsentStore());
            var ads = new GameplayAdsFixture();
            var unavailable = new UnavailableFrontierProvider();
            rt.Ui.DebugSetServices(new FrontierServices(consent, ads, unavailable, unavailable, unavailable,
                unavailable, unavailable, unavailable, new LocalTimeService(), unavailable));
            rt.Ui.DebugMenu("shards");
            yield return null;
            var watch = rt.Ui.DebugRoot.Q<Button>("shards-watch-ad");
            Assert.IsNotNull(watch, "An optional offer must be discoverable before advertising opt-in.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = watch; watch.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("rewarded-consent"));
            Assert.AreEqual(0, ads.calls);
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.IsFalse(consent.Current.adsAllowed);
            Assert.AreEqual(0, ads.calls);
            Assert.IsNull(rt.State.GameplayReward);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = watch; watch.SendEvent(submit); }
            var allow = rt.Ui.DebugRoot.Q<Button>("rewarded-consent-allow");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = allow; allow.SendEvent(submit); }
            Assert.IsTrue(consent.Current.adsAllowed);
            Assert.IsFalse(consent.Current.analyticsAllowed);
            Assert.IsFalse(consent.Current.onlineServicesAllowed);
            Assert.AreEqual(1, ads.calls);
            ads.pending.SetResult(ServiceResult<RewardedAdResult>.Failed("No fill"));
            yield return null;
            Assert.AreEqual("cancelled", rt.State.GameplayReward.state);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("shards-watch-ad"));
        }

        [UnityTest]
        public IEnumerator PlaceAndShardPurchaseShareOneRowAndSelectingShardsDoesNotSpendBeforePlacement()
        {
            var seed = new GameState(GameDatabase.Load(), false);
            Assert.IsTrue(seed.Save());
            string savePath = Path.Combine(saveDir, "frontier_save.json");
            var save = SaveSerializer.Instance.DeserializeV2(File.ReadAllText(savePath)).Normalize();
            save.wallet.Add(new WalletEntry { currency = "shards", amount = 10000 });
            File.WriteAllText(savePath, SaveSerializer.Instance.Serialize(save));
            new GameObject("ShardBuildBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Ui.DebugShop(0);
            yield return null;
            var card = rt.Ui.DebugRoot.Q("shop-structure-refinery");
            var place = card.Q<Button>("shop-place-refinery");
            var buy = card.Q<Button>("shop-shards-refinery");
            Assert.IsNotNull(place);
            Assert.IsNotNull(buy);
            Assert.AreSame(place.parent, buy.parent);
            Assert.AreEqual(FlexDirection.Row, place.parent.resolvedStyle.flexDirection);
            Assert.AreEqual(place.worldBound.y, buy.worldBound.y, 1);
            Assert.LessOrEqual(buy.worldBound.xMax, card.worldBound.xMax);
            Assert.GreaterOrEqual(buy.worldBound.height, UiKit.Size.Touch - 1, "Allow panel-scale pixel rounding.");
            int before = rt.State.ShardBalance, count = rt.State.structures.Count;
            Assert.IsTrue(buy.enabledInHierarchy);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = buy; buy.SendEvent(submit); }
            Assert.AreEqual(before, rt.State.ShardBalance);
            Assert.AreEqual(count, rt.State.structures.Count);
            Assert.IsTrue(rt.Ui.HandleBack());
            Assert.AreEqual(before, rt.State.ShardBalance);
            rt.Ui.DebugShop(0);
            buy = rt.Ui.DebugRoot.Q<Button>("shop-shards-refinery");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = buy; buy.SendEvent(submit); }
            int cost = rt.State.StructureShardCost(rt.Db.FindStructure("refinery"));
            rt.Ui.DebugTapBuildSlot(0);
            Assert.IsTrue(rt.State.IsOperational(rt.State.StructureAt(rt.State.planet, 0)));
            Assert.AreEqual(before - cost + rt.Db.shardRules.data.atlasStructureShards, rt.State.ShardBalance);
            rt.Ui.DebugTapBuildSlot(0);
            Assert.AreEqual(before - cost + rt.Db.shardRules.data.atlasStructureShards, rt.State.ShardBalance);
        }

        [UnityTest]
        public IEnumerator ShortagesKeepQuantitiesAndTrackedProjectsWithoutHistoryButtons()
        {
            new GameObject("ShortageBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            Assert.IsFalse(rt.Services.Consent.Current.hasDecision, "Isolated saves must not inherit player consent.");
            rt.State.backpack.Clear();
            rt.Ui.DebugShip(0);
            yield return null;
            var upgrade = rt.Ui.DebugRoot.Q("upgrade-pack");
            var track = upgrade.Q<Button>(className: "fr-project-track");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = track; track.SendEvent(submit); }
            upgrade = rt.Ui.DebugRoot.Q("upgrade-pack");
            var chip = upgrade.Q<Button>(className: "fr-itemchip-find");
            Assert.IsNotNull(chip);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = chip; chip.SendEvent(submit); }
            yield return null;
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-return"));
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-previous"));
            foreach (var label in rt.Ui.DebugRoot.Q(className: "fr-project-body").Query<Label>(className: "fr-small").ToList())
                Assert.AreEqual(WhiteSpace.Normal, label.resolvedStyle.whiteSpace, "Exact shortfalls must stay readable.");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text.Contains("Still missing:")));
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-overlay").Q<Button>("shortage-track"),
                "Resource help only exposes source actions; project tracking remains on the originating card.");
            rt.Ui.DebugShortage(rt.Db.FindResource("stone"), 17);
            yield return null;
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text.Contains("Need 17")));
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-return"));
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-previous"));
            Assert.AreEqual(0, rt.State.Count(rt.Db.FindResource("wood")));
            var close = rt.Ui.DebugRoot.Q<Button>("shortage-close");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = close; close.SendEvent(submit); }
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-overlay"));
            rt.Ui.DebugShortage(rt.Db.FindResource("wood"), 17);
            var buildSource = rt.Ui.DebugRoot.Q<Button>("shortage-build-producer");
            Assert.IsNotNull(buildSource);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = buildSource; buildSource.SendEvent(submit); }
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-overlay"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shop-structure-" + rt.Db.StructureOfKind(StructureKind.Lumber).id));
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Lumber), 0);
            yield return null;
            rt.Ui.DebugShortage(rt.Db.FindResource("wood"), 17);
            var produce = rt.Ui.DebugRoot.Q<Button>("shortage-harvest");
            Assert.IsNotNull(produce);
            Assert.IsTrue(produce.Query<Label>().ToList().Exists(label => label.text == UiText.Get("project.harvest")));
            Assert.AreEqual(0, rt.State.Count(rt.Db.FindResource("wood")), "Finding a source never grants resources.");
            rt.Ui.DebugShortage(rt.Db.FindResource("wood"), 17);
            var overlay = rt.Ui.DebugRoot.Q("shortage-overlay");
            using (var down = PointerDownEvent.GetPooled()) { down.target = overlay; overlay.SendEvent(down); }
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-overlay"), "Tapping the backdrop dismisses only the shortage.");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shop-structure-" + rt.Db.StructureOfKind(StructureKind.Lumber).id));
            rt.Ui.DebugProject();
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("project-open"));
            var open = rt.Ui.DebugRoot.Q<Button>("project-open");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = open; open.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("upgrade-pack"), "Explicitly tracked projects still open their target.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-return"));
            rt.Ui.DebugMap(null);
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-previous"));
            rt.Ui.DebugMenu("tutorial");
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("tutorial.map.body")));
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(l => l.text == UiText.Get("network.help")));
            rt.Ui.DebugShortage(rt.Db.FindResource("wood"), 17);
            produce = rt.Ui.DebugRoot.Q<Button>("shortage-harvest");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = produce; produce.SendEvent(submit); }
            Assert.IsNull(rt.Ui.DebugRoot.Q("shortage-overlay"));
            Assert.IsTrue(rt.Ui.DebugBusy, "The labeled Harvest action starts the minigame directly.");
        }

        [UnityTest]
        public IEnumerator ShortageActionsWrapTogetherOnNarrowPanelsWithoutShrinkingTouchTargets()
        {
            new GameObject("ShortageLayoutBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.State.backpack.Clear();
            var wood = rt.Db.FindResource("wood");
            var warehouse = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.Warehouse), 0);
            var storage = rt.State.StorageFor(warehouse);
            storage.slots[0].resourceId = wood.id;
            storage.slots[0].count = 12;
            rt.Ui.DebugShortage(wood, 17);
            var overlay = rt.Ui.DebugRoot.Q("shortage-overlay");
            Assert.IsNotNull(overlay);
            overlay.Q(className: "fr-shortage").style.width = 440;
            yield return null;
            yield return null;
            var actions = overlay.Q("shortage-actions");
            var buttons = overlay.Query<Button>(className: "fr-btn").ToList();
            Assert.GreaterOrEqual(buttons.Count, 2, "Exercise storage and Atlas actions.");
            Assert.AreEqual(FlexDirection.Column, actions.resolvedStyle.flexDirection);
            foreach (var button in buttons)
            {
                Assert.GreaterOrEqual(button.layout.height, UiKit.Size.Touch - 1);
                Assert.IsNotNull(button.Q<Label>(className: "fr-btn-label"));
                Assert.GreaterOrEqual(button.layout.x, 0);
                Assert.LessOrEqual(button.layout.xMax, button.parent.layout.width + 1);
            }
            StringAssert.Contains(rt.State.planet.Name, overlay.Q<Button>("shortage-withdraw").tooltip);
            Assert.AreEqual(12, WarehouseOps.Held(storage, wood.id), "Changing layout never spends stored resources.");
        }

        [UnityTest]
        public IEnumerator ResearchOmitsGateShortcutsAndTrackingStarsResumeLiveDestinations()
        {
            new GameObject("ProjectControlsBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.Ui.DebugResearch();
            yield return null;
            var lab = rt.Ui.DebugRoot.Q<Button>("project-local-lab");
            Assert.IsNull(lab);
            Assert.AreEqual(0, rt.Ui.DebugRoot.Query(className: "fr-project-gates").ToList().Count,
                "Research cards retain written requirements and stars, not wrapping shortcut buttons.");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>(className: "fr-project-track"));
            rt.Ui.DebugShop(3);
            yield return null;
            yield return null;
            var definition = rt.Db.StructureOfKind(StructureKind.ResearchLab);
            var card = rt.Ui.DebugRoot.Q("shop-structure-" + definition.id);
            Assert.IsNotNull(card, "The Research Lab remains available in Build > Utility.");
            yield return null;

            var track = card.Q<Button>("track-build-" + definition.id);
            Assert.IsNotNull(track);
            Assert.IsTrue(track.ClassListContains("fr-star-action"));
            Assert.AreEqual(0f, track.resolvedStyle.backgroundColor.a, 0.001);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = track; track.SendEvent(submit); }
            Assert.AreEqual(definition.id, rt.State.TrackedProject.id);
            track = rt.Ui.DebugRoot.Q<Button>("track-build-" + definition.id);
            Assert.IsTrue(track.ClassListContains("fr-project-track-on"));
            Assert.AreEqual(UiText.Get("project.clear"), track.tooltip);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = track; track.SendEvent(submit); }
            Assert.IsFalse(rt.State.HasTrackedProject);
            track = rt.Ui.DebugRoot.Q<Button>("track-build-" + definition.id);
            Assert.IsFalse(track.ClassListContains("fr-project-track-on"));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = track; track.SendEvent(submit); }
            rt.Ui.DebugReset();
            rt.State.DismissFirstSessionGuide();
            rt.State.Notify();
            yield return null;
            yield return null;
            var resume = rt.Ui.DebugRoot.Q<Button>("project-resume");
            Assert.AreEqual(0, resume.Query<Label>().ToList().Count);
            Assert.AreEqual(DisplayStyle.Flex, resume.resolvedStyle.display);
            Assert.AreEqual(UIRoot.HudTopInset + UiKit.Space.S16, resume.resolvedStyle.top, 1);
            Assert.AreEqual(UiKit.Space.S16, resume.style.right.value.value, 1);
            Assert.AreEqual(UiKit.Space.S16, resume.parent.worldBound.xMax - resume.worldBound.xMax, 1);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = resume; resume.SendEvent(submit); }
            var open = rt.Ui.DebugRoot.Q<Button>("project-open");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = open; open.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("shop-structure-" + definition.id), "Resuming a Utility project uses the same shop destination.");
            rt.Ui.DebugMenu("tutorial");
            var text = rt.Ui.DebugRoot.Query<Label>().ToList();
            foreach (var key in new[] { "build", "gather", "storage", "refine", "defend", "research", "upgrade", "travel", "expand" })
                Assert.IsTrue(text.Exists(label => label.text == UiText.Get("tutorial." + key + ".body")), key);
        }

        [UnityTest]
        public IEnumerator TrackedMaterialsUseScannerCoverageAndRememberDiscoveriesWithoutSearchLeaks()
        {
            new GameObject("TrackedMapBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            rt.State.backpack.Clear();
            var pack = rt.Db.FindUpgrade("pack");
            var project = new PlayerProject { kind = "upgrade", id = pack.id,
                target = rt.State.Level(pack) + 1, planetId = rt.State.planet.Id };
            Assert.IsTrue(rt.State.TrackProject(project, out var error), error);
            rt.Ui.DebugMap(null);
            yield return null;
            Assert.IsTrue(rt.Ui.DebugMapProjectMatch(rt.State.planet));
            Assert.IsTrue(rt.Ui.DebugRoot.Q<Button>("map-planet-" + rt.State.planet.Id).ClassListContains("fr-map-project-world"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("map-project-resource-wood"));
            Assert.AreEqual(UiText.Get("map.filter.project"), rt.Ui.DebugRoot.Q<DropdownField>(className: "fr-map-filter").value);
            Assert.AreEqual(rt.State.ScannerRangeLy, rt.Ui.DebugMapSurveyRadius(rt.State.planet), 0.001);
            rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.RadarTower), 0, 3);
            rt.State.Notify();
            Assert.Greater(rt.Ui.DebugMapSurveyRadius(rt.State.planet), rt.State.ScannerRangeLy);
            Assert.AreEqual(rt.State.ScannerRangeLy + rt.State.RadarRangeBonus(rt.State.planet),
                rt.Ui.DebugMapSurveyRadius(rt.State.planet), 0.001);

            var distant = rt.State.universe.FindGenerated(d => d.HasResource("wood"), 8, 0, 1000);
            Assert.IsNotNull(distant);
            Assert.IsFalse(rt.Ui.DebugMapSurveyed(distant));
            string origin = rt.Ui.DebugMapSelectedId;
            rt.Ui.DebugMapSearch(distant.Id);
            Assert.AreEqual(origin, rt.Ui.DebugMapSelectedId, "A canonical id cannot bypass scanners.");
            rt.Ui.DebugMapSearch(distant.Name);
            Assert.AreEqual(origin, rt.Ui.DebugMapSelectedId, "A name cannot bypass scanners.");
            rt.Ui.DebugMapSearch(distant.Star.Id);
            Assert.AreEqual(origin, rt.Ui.DebugMapSelectedId, "A system id cannot bypass scanners.");
            rt.Ui.DebugMapSearch(distant.Star.X.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," +
                distant.Star.Y.ToString(System.Globalization.CultureInfo.InvariantCulture));
            yield return null;
            Assert.IsFalse(rt.Ui.DebugMapSurveyed(distant), "Panning to coordinates is not discovery.");
            Assert.IsFalse(rt.Ui.DebugMapProjectMatch(distant));
            rt.State.RecordMapDiscoveries(new[] { distant.Star });
            rt.State.Notify();
            rt.Ui.DebugMapSearch(distant.Name);
            Assert.AreEqual(distant.Id, rt.Ui.DebugMapSelectedId);
            Assert.IsTrue(rt.Ui.DebugMapProjectMatch(distant), "Previously scanned materials stay marked outside current coverage.");
            rt.State.Save();
            rt.Ui.DebugMap(null);
            rt.Ui.DebugMapSearch(distant.Id);
            Assert.AreEqual(distant.Id, rt.Ui.DebugMapSelectedId, "Reopening preserves discovered destinations.");
            foreach (var cost in rt.State.ProjectState(project).costs)
                rt.State.backpack.Set(cost.resource.id, cost.amount);
            rt.State.Notify();
            Assert.IsFalse(rt.Ui.DebugMapProjectMatch(distant), "Materials already available no longer need a source highlight.");
            rt.State.backpack.Clear();
            rt.State.Notify();
            Assert.IsTrue(rt.Ui.DebugMapProjectMatch(distant));
            Assert.IsTrue(rt.State.TrackProject(null, out error), error);
            Assert.IsFalse(rt.Ui.DebugMapProjectMatch(distant), "Untracking clears the map highlights.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("map-project-resource-wood"));
        }

        [UnityTest]
        public IEnumerator ResourceCostsWrapInsideTheirContainerWithoutNestedScrolling()
        {
            new GameObject("CostLayoutBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var costs = new List<ItemAmount>();
            foreach (var id in new[] { "wood", "stone", "fuel", "planks" })
            {
                var resource = rt.Db.FindResource(id);
                if (resource != null) costs.Add(new ItemAmount(resource, 1234567));
            }
            var container = new VisualElement();
            container.style.position = Position.Absolute;
            container.style.width = 360;
            var row = UiKit.CostRow(costs, rt.State, true, resource => { }, resource => 123456);
            container.Add(row);
            rt.Ui.DebugRoot.Add(container);
            foreach (float width in new[] { 360f, 700f })
            {
                container.style.width = width;
                for (int i = 0; i < 3; i++) yield return null;
                Assert.IsNull(row.Q<ScrollView>());
                Assert.AreEqual(Wrap.Wrap, row.resolvedStyle.flexWrap);
                foreach (var chip in row.Children())
                {
                    Assert.GreaterOrEqual(chip.worldBound.xMin, row.worldBound.xMin - 1);
                    Assert.LessOrEqual(chip.worldBound.xMax, row.worldBound.xMax + 1);
                }
                Assert.Greater(row.resolvedStyle.height, row.ElementAt(0).resolvedStyle.height, "Costs should form multiple lines.");
            }
            container.Clear();
            container.style.flexDirection = FlexDirection.Row;
            var simpleCost = new List<ItemAmount> { new ItemAmount(costs[0].resource, 10) };
            var missing = UiKit.CostRow(simpleCost, rt.State, true, resource => { }, resource => 0);
            var owned = UiKit.CostRow(simpleCost, rt.State, true, resource => { }, resource => 20);
            container.Add(missing);
            container.Add(owned);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual(owned[0].resolvedStyle.height, missing[0].resolvedStyle.height, 0.1f,
                "Missing-resource buttons and owned-resource chips keep the same height.");
            Assert.Less(missing[0].resolvedStyle.height, UiKit.Size.Touch,
                "Costs use the tighter chip height, not a full-size action button.");
            container.RemoveFromHierarchy();
        }

        [UnityTest]
        public IEnumerator ResearchShipNavigationAndDockCapacityUseThePlayerFlow()
        {
            new GameObject("CommandDockBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            var top = rt.Ui.DebugRoot.Q(className: "fr-topbar");
            Assert.AreEqual(3, top.Query(className: "fr-chip").ToList().Count,
                "The top bar contains fuel, Nova Shards and level, not a duplicate backpack chip.");
            var shards = top.Q<Label>("hud-nova-shards");
            Assert.IsNotNull(shards);
            Assert.AreEqual(rt.State.ShardBalance.ToString("N0"), shards.text);
            Assert.IsTrue(rt.State.TryCreateCloudSaveSnapshot(out var shardSave, out string shardError), shardError);
            shardSave.wallet.Clear();
            shardSave.wallet.Add(new WalletEntry { currency = "shards", amount = 1234 });
            Assert.IsTrue(rt.State.TryRestoreCloudSave(shardSave, out shardError), shardError);
            Assert.AreEqual(1234.ToString("N0"), shards.text, "The HUD reflects wallet changes without reopening a panel.");
            Assert.AreEqual(UiText.Get("hyperspace.revive.balance", 1234), shards.tooltip);
            var dockLabels = rt.Ui.DebugRoot.Q(className: "fr-dock").Query<Label>(className: "fr-dock-label").ToList();
            CollectionAssert.AreEqual(new[] { "RESEARCH", "MAP", "SHIP", "BUILD" }, dockLabels.ConvertAll(label => label.text));
            var pack = rt.Ui.DebugRoot.Q<Button>("dock-ship");
            Assert.IsNull(pack.Q("pack-capacity-gauge"));
            Assert.IsNull(pack.Q<Label>("pack-capacity-text"));
            rt.Ui.DebugEmptyPack();
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label =>
                label.text == UiText.Get("pack.capacity", 0, rt.State.Slots)),
                "Cargo retains its capacity information.");
            string resourceId = rt.Db.resources[0].id;
            rt.State.backpack.Set(resourceId, rt.State.backpack.StackSizeOf(resourceId) * rt.State.Slots);
            rt.State.Notify();
            Assert.IsTrue(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label =>
                label.text == UiText.Get("pack.capacity.rearrange", rt.State.SlotsUsed, rt.State.Slots)),
                "Cargo still reports a full hold after it changes.");

            rt.Ui.DebugResearch();
            var navigation = rt.Ui.DebugRoot.Q("research-navigation");
            Assert.AreEqual(2, navigation.childCount, "Research owns technology and global improvements.");
            var labels = navigation.Query<Label>().ToList();
            Assert.IsFalse(labels.Exists(label => label.text == UiText.Get("command.bases") || label.text == UiText.Get("builders.tab")));
            foreach (string key in new[] { "research.tab.tech", "research.tab.improvements" })
                Assert.IsTrue(labels.Exists(label => label.text == UiText.Get(key)), key);
            rt.Ui.DebugResearch(1);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("upgrade-turret"), "Global defense upgrades belong to Research.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("upgrade-pack"));
            rt.Ui.DebugShip(2);
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("upgrade-fuel_tank"));
            Assert.IsNull(rt.Ui.DebugRoot.Q("upgrade-turret"));
            Assert.IsFalse(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("research.branch")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = pack; pack.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("ship-navigation"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("upgrade-pack"), "The Ship dock always opens Cargo, including its capacity upgrade.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("upgrade-fuel_tank"));
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("pack-open-tanks"));
            rt.Ui.DebugFuelTanks();
            var fuelUpgrade = rt.Ui.DebugRoot.Q<Button>("fuel-open-upgrades");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = fuelUpgrade; fuelUpgrade.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("upgrade-fuel_tank"), "Fuel upgrades route to Ship systems, not Research.");
            rt.Ui.DebugMap(null);
            var network = rt.Ui.DebugRoot.Q<Button>("map-open-network");
            Assert.IsNotNull(network);
            Assert.IsFalse(network.enabledSelf, "The network is disabled until a local Warp Gate is completed.");
            Assert.AreEqual(network, network.parent.ElementAt(network.parent.childCount - 1), "Network is the last Map detail.");
            Assert.IsNull(rt.Ui.DebugRoot.Q("map-open-ship"));
            var pin = rt.Ui.DebugRoot.Q<Toggle>("map-pin-toggle");
            Assert.IsTrue(pin.parent.ClassListContains("fr-map-card-actions"));
            Assert.IsTrue(pin.parent.ElementAt(0) is Label);
            var gate = rt.State.DebugPlace(rt.Db.StructureOfKind(StructureKind.WarpGate), 0);
            rt.State.DebugSetBuilderJob(gate, 600);
            rt.Ui.DebugMap(null);
            Assert.IsFalse(rt.Ui.DebugRoot.Q<Button>("map-open-network").enabledSelf,
                "An unfinished gate must not enable the network.");
            rt.State.DebugSetBuilderJob(gate, 0);
            rt.Ui.DebugMap(null);
            network = rt.Ui.DebugRoot.Q<Button>("map-open-network");
            Assert.IsTrue(network.enabledSelf);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = network; network.SendEvent(submit); }
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("network-open-map"), "The Map dock already provides this route.");
            Assert.IsNotNull(rt.Ui.DebugRoot.Q<Button>("network-complete"));
            rt.Ui.DebugMenu("goals");
            var expand = rt.Ui.DebugRoot.Q<Button>("goals-toggle-all");
            Assert.IsNotNull(expand);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = expand; expand.SendEvent(submit); }
            var shipObjective = rt.Ui.DebugRoot.Q<Button>("objective-action-jump_range_1");
            Assert.IsNotNull(shipObjective);
            Assert.IsTrue(shipObjective.Query<Label>().ToList().Exists(label => label.text == UiText.Get("goals.action.ship")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = shipObjective; shipObjective.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("upgrade-jump"), "Jump-range objectives route to Ship systems.");
            rt.Ui.DebugShop(0);
            Assert.IsNull(rt.Ui.DebugRoot.Q("build-jobs"));
            Assert.IsNull(rt.Ui.DebugRoot.Q("build-harvest"));
            rt.Ui.DebugReset();
            Assert.IsTrue(rt.Surface.SelectStructure(gate));
            Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("structure-open-jobs"));
            var jobs = rt.Ui.DebugRoot.Q<Button>("world-open-jobs");
            Assert.IsNotNull(jobs, "Construction jobs and recruitment remain accessible below the camera.");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = jobs; jobs.SendEvent(submit); }
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("builder-jobs"));
            Assert.IsNull(rt.Ui.DebugRoot.Q("research-navigation"));
            rt.Ui.DebugAtlas(0);
            var atlasFind = rt.Ui.DebugRoot.Q<Button>(className: "fr-resource-find-icon");
            Assert.IsNotNull(atlasFind);
            Assert.IsNull(atlasFind.Q<Label>());
            Assert.IsFalse(rt.Ui.DebugRoot.Query<Label>().ToList().Exists(label => label.text == UiText.Get("atlas.resource.find")));
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = atlasFind; atlasFind.SendEvent(submit); }
            yield return null;
            Assert.IsNotNull(rt.Ui.DebugRoot.Q("map-pin-toggle"), "The Atlas item icon retains deposit-map navigation.");
            rt.Ui.DebugReset();
        }

        [UnityTest]
        public IEnumerator Map_OpensOrbitalChart_WithSelectablePlanets_AndKeepsUniverseNavigation()
        {
            ScreenMetrics.SetVirtual(1080, 1920);
            var targetTexture = new RenderTexture(1080, 1920, 0);
            targetTexture.Create();
            try
            {
                new GameObject("OrbitalMapBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                rt.Document.panelSettings.targetTexture = targetTexture;
                rt.Ui.DebugMap(null);
                for (int i = 0; i < 10; i++) yield return null;
                Assert.IsTrue(rt.Ui.DebugMapInSystem, "The map should start with readable planet orbits, not a star field.");
                var chart = rt.Ui.DebugRoot.Q("map-viewport");
                Assert.IsNotNull(chart);
                var pin = rt.Ui.DebugRoot.Q<Toggle>("map-pin-toggle");
                Assert.IsNotNull(pin);
                Assert.GreaterOrEqual(pin.layout.height, UiKit.Size.Touch - 1, "The compact header checkbox keeps a phone-sized hit target.");
                Assert.Less(pin.layout.width, pin.parent.parent.layout.width * 0.5f,
                    "Pinning belongs under the status at the right, not across the whole card.");
                Assert.Less(Mathf.Abs(pin.Q<Label>(className: "unity-toggle__label").worldBound.center.y -
                    pin.Q(className: "unity-toggle__input").worldBound.center.y), 2f,
                    "Pin text and checkbox share one compact row under the status.");
                Assert.IsFalse(pin.value);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = pin; pin.SendEvent(submit); }
                Assert.IsTrue(rt.State.IsMapPinned(rt.State.planet.Id));
                pin = rt.Ui.DebugRoot.Q<Toggle>("map-pin-toggle");
                Assert.IsTrue(pin.value);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = pin; pin.SendEvent(submit); }
                Assert.IsFalse(rt.State.IsMapPinned(rt.State.planet.Id));
                yield return null;
                var worlds = rt.State.universe.PlanetsOf(rt.State.planet.Star);
                Assert.Greater(worlds.Count, 1);
                float previous = 0;
                foreach (var planet in worlds)
                {
                    var node = chart.Q<Button>("map-planet-" + planet.Id);
                    Assert.IsNotNull(node, planet.Name + " needs a native touch/keyboard target.");
                    Assert.AreEqual(DisplayStyle.Flex, node.resolvedStyle.display);
                    Assert.GreaterOrEqual(node.layout.width, 96);
                    float radius = rt.Ui.DebugMapOrbitRadius(planet);
                    Assert.Greater(radius, previous, "Orbit lanes must remain distinct.");
                    Assert.LessOrEqual(radius + 48, Mathf.Min(chart.layout.width, chart.layout.height) * 0.5f);
                    previous = radius;
                }
                var destination = worlds[1];
                var destinationButton = chart.Q<Button>("map-planet-" + destination.Id);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = destinationButton; destinationButton.SendEvent(submit); }
                Assert.AreEqual(destination.Id, rt.Ui.DebugMapSelectedId);
                var mode = rt.Ui.DebugRoot.Q<Button>("map-switch-view");
                Assert.AreEqual(UiText.Get("map.mode.neighbors"), mode.text);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = mode; mode.SendEvent(submit); }
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsFalse(rt.Ui.DebugMapInSystem);
                Assert.IsTrue(rt.Ui.DebugMapInNeighbors);
                Assert.AreEqual(UiText.Get("map.mode.overview"), mode.text);
                var readout = rt.Ui.DebugRoot.Q<Label>("map-scale-readout");
                var hideControls = rt.Ui.DebugRoot.Q<Button>("map-hide-controls");
                Assert.IsFalse(readout.worldBound.Overlaps(hideControls.worldBound),
                    "The scale readout must reserve the measured Hide button width on phones.");
                Assert.AreEqual(DisplayStyle.None, chart.Q<Button>("map-planet-" + destination.Id).resolvedStyle.display);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = mode; mode.SendEvent(submit); }
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsFalse(rt.Ui.DebugMapInNeighbors);
                Assert.AreEqual(UiText.Get("map.mode.orbits"), mode.text);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = mode; mode.SendEvent(submit); }
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsTrue(rt.Ui.DebugMapInSystem);
                Assert.AreEqual(destination.Id, rt.Ui.DebugMapSelectedId, "Changing chart scale cannot change the destination.");
                var zoomOut = rt.Ui.DebugRoot.Q<Button>("map-zoom-out");
                var zoomIn = rt.Ui.DebugRoot.Q<Button>("map-zoom-in");
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = zoomOut; zoomOut.SendEvent(submit); }
                Assert.IsTrue(rt.Ui.DebugMapInSystem, "Preset zoom begins from the visible scale rather than snapping.");
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsTrue(rt.Ui.DebugMapInNeighbors, "One minus press eases to expanded neighbors.");
                deadline = Time.realtimeSinceStartup + 8;
                while (chart.Q<Button>("map-system-" + rt.State.planet.Star.Id) == null &&
                    Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsNotNull(chart.Q<Button>("map-system-" + rt.State.planet.Star.Id));
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = zoomOut; zoomOut.SendEvent(submit); }
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsFalse(rt.Ui.DebugMapInNeighbors);
                Assert.IsFalse(rt.Ui.DebugMapInSystem);
                Assert.IsFalse(zoomOut.enabledSelf, "Overview is the final zoom level.");
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = zoomIn; zoomIn.SendEvent(submit); }
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsTrue(rt.Ui.DebugMapInNeighbors);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = zoomIn; zoomIn.SendEvent(submit); }
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsTrue(rt.Ui.DebugMapInSystem);
                Assert.IsFalse(zoomIn.enabledSelf);
                rt.Ui.DebugMapPan(100000, -100000);
                double panned = rt.Ui.DebugMapCenterX - destination.Star.X;
                Assert.Greater(Math.Abs(panned), 0.001, "The local chart can be panned to look around its orbits.");
                rt.Ui.DebugMapPan(100000, -100000);
                Assert.AreEqual(panned, rt.Ui.DebugMapCenterX - destination.Star.X, 0.001,
                    "Panning the local chart is bounded by the same surveyed-content envelope as other scales.");
                rt.Ui.DebugMapSearch("12000,-3000");
                Assert.IsFalse(rt.Ui.DebugMapInSystem, "Coordinates should reveal the universe, not leave a detached orbital chart.");
                double boundedX = rt.Ui.DebugMapCenterX;
                rt.Ui.DebugMapPan(-1000000, 1000000);
                Assert.Less(Math.Abs(rt.Ui.DebugMapCenterX - rt.State.planet.Star.X), 500,
                    "A huge drag must remain near surveyed or remembered systems.");
                Assert.Less(Math.Abs(boundedX - rt.State.planet.Star.X), 500);
                rt.Ui.DebugMapSearch("glacia");
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.IsTrue(rt.Ui.DebugMapInSystem, "Finding a planet should reveal its orbits.");
                Assert.AreEqual(rt.State.universe.Get("glacia").Id, rt.Ui.DebugMapSelectedId);
                rt.Ui.DebugReset();
            }
            finally
            {
                if (FrontierRuntime.Current != null) FrontierRuntime.Current.Document.panelSettings.targetTexture = null;
                ScreenMetrics.ClearVirtual();
                targetTexture.Release();
                Object.Destroy(targetTexture);
            }
        }

        [UnityTest]
        public IEnumerator Map_ContinuousZoom_KeepsPlanetPositionsAcrossThresholds_AndBoundsPanAtEveryScale()
        {
            ScreenMetrics.SetVirtual(1080, 1920);
            var texture = new RenderTexture(1080, 1920, 0);
            texture.Create();
            try
            {
                new GameObject("ContinuousMapBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                rt.Document.panelSettings.targetTexture = texture;
                rt.Ui.DebugMap(null);
                for (int i = 0; i < 10; i++) yield return null;
                var chart = rt.Ui.DebugRoot.Q("map-viewport");
                var worlds = rt.State.universe.PlanetsOf(rt.State.planet.Star);
                string selection = rt.Ui.DebugMapSelectedId;
                rt.Ui.DebugMapPan(20f, 10f);
                double center = rt.Ui.DebugMapCenterX;
                foreach (float threshold in new[] { 4f, 8f })
                {
                    rt.Ui.DebugMapContinuousZoom(threshold - 0.001f);
                    var before = worlds.Select(planet => rt.Ui.DebugMapPlanetPoint(planet)).ToArray();
                    rt.Ui.DebugMapContinuousZoom(threshold + 0.001f);
                    for (int i = 0; i < worlds.Count; i++)
                        Assert.Less(Vector2.Distance(before[i], rt.Ui.DebugMapPlanetPoint(worlds[i])), 0.5f,
                            "Actual planet geometry, not just opacity, must be continuous across " + threshold);
                    Assert.AreEqual(center, rt.Ui.DebugMapCenterX, 0.0001, "Detail thresholds cannot re-clamp the center.");
                }
                rt.Ui.DebugMapContinuousZoom(6.25f);
                var anchor = new Vector2(chart.layout.width * 0.55f, chart.layout.height * 0.55f);
                Vector2 starBefore = rt.Ui.DebugMapStarPoint(rt.State.planet);
                rt.Ui.DebugMapPinchRatio(1.01f, anchor);
                Assert.AreEqual(6.3125f, rt.Ui.DebugMapContinuousScale, 0.0001f, "Even a one-percent pinch updates immediately.");
                Assert.Less(Vector2.Distance(anchor + (starBefore - anchor) * 1.01f,
                    rt.Ui.DebugMapStarPoint(rt.State.planet)), 0.01f, "Pinch anchors the world under the fingers.");
                rt.Ui.DebugMapPinchRatio(1f / 1.01f, anchor);
                Assert.AreEqual(6.25f, rt.Ui.DebugMapContinuousScale, 0.0001f, "Reversing a pinch never snaps to a preset.");
                rt.Ui.DebugMapPinchRatio(float.NaN, anchor);
                Assert.AreEqual(6.25f, rt.Ui.DebugMapContinuousScale);
                foreach (float scale in new[] { 1f, 2.5f, 4f, 7.9f, 8.1f, 12f })
                {
                    rt.Ui.DebugMapContinuousZoom(scale);
                    rt.Ui.DebugMapPan(100000f, -100000f);
                    double edge = rt.Ui.DebugMapCenterX;
                    rt.Ui.DebugMapPan(100000f, -100000f);
                    Assert.AreEqual(edge, rt.Ui.DebugMapCenterX, 0.0001, "Huge pans are bounded at " + scale);
                    rt.Ui.DebugMapPan(-20f, 0f);
                    Assert.Greater(rt.Ui.DebugMapCenterX, edge, "Panning remains meaningful at " + scale);
                }
                Assert.AreEqual(selection, rt.Ui.DebugMapSelectedId);
                rt.Ui.DebugReset();
            }
            finally
            {
                if (FrontierRuntime.Current != null) FrontierRuntime.Current.Document.panelSettings.targetTexture = null;
                ScreenMetrics.ClearVirtual();
                texture.Release();
                Object.Destroy(texture);
            }
        }

        [UnityTest]
        public IEnumerator Map_WheelZoom_IsProportionalAnchoredAndInterruptible_WithoutPresetSnaps()
        {
            ScreenMetrics.SetVirtual(1080, 1920);
            var texture = new RenderTexture(1080, 1920, 0);
            texture.Create();
            try
            {
                new GameObject("MapWheelBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                rt.Document.panelSettings.targetTexture = texture;
                rt.Ui.DebugMap(null);
                for (int i = 0; i < 10; i++) yield return null;
                var chart = rt.Ui.DebugRoot.Q("map-viewport");
                var anchor = new Vector2(chart.layout.width * 0.55f, chart.layout.height * 0.55f);
                void Wheel(float delta)
                {
                    using (var evt = WheelEvent.GetPooled(new Event { type = EventType.ScrollWheel,
                        mousePosition = chart.LocalToWorld(anchor), delta = new Vector2(0f, delta) }))
                    { evt.target = chart; chart.SendEvent(evt); }
                }
                rt.Ui.DebugMapContinuousZoom(6.25f);
                Vector2 starBefore = rt.Ui.DebugMapStarPoint(rt.State.planet);
                Wheel(0.6f);
                Wheel(0.6f);
                Assert.AreEqual(6.25f, rt.Ui.DebugMapContinuousScale, "A wheel event sets a target, not a new view.");
                yield return new WaitForSecondsRealtime(0.65f);
                float smallRatio = rt.Ui.DebugMapContinuousScale / 6.25f;
                Assert.AreEqual(Mathf.Exp(-0.024f), smallRatio, 0.0001f, "Fractional wheels are proportional and deduplicated.");
                Assert.Less(Vector2.Distance(anchor + (starBefore - anchor) * smallRatio,
                    rt.Ui.DebugMapStarPoint(rt.State.planet)), 0.02f, "Wheel anchors the projected world.");
                rt.Ui.DebugMapContinuousZoom(6.25f);
                Wheel(1.2f);
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.AreEqual(smallRatio * smallRatio, rt.Ui.DebugMapContinuousScale / 6.25f, 0.0001f,
                    "Doubling wheel magnitude doubles logarithmic zoom distance.");
                rt.Ui.DebugMapContinuousZoom(6.25f);
                Wheel(12f);
                yield return null;
                Assert.Greater(rt.Ui.DebugMapContinuousScale, 6.25f * Mathf.Exp(-0.48f),
                    "Wheel zoom advances toward its proportional target instead of snapping to it.");
                float interrupted = rt.Ui.DebugMapContinuousScale;
                rt.Ui.DebugMapPinchRatio(1.01f, anchor);
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.AreEqual(interrupted * 1.01f, rt.Ui.DebugMapContinuousScale, 0.0001f,
                    "A direct pinch cancels outstanding wheel momentum.");
                rt.Ui.DebugMapContinuousZoom(7.6f);
                rt.Ui.DebugMapPinchRatio(1.01f, anchor);
                yield return null;
                var selectedButton = chart.Q<Button>("map-planet-" + rt.State.planet.Id);
                Assert.AreEqual(DisplayStyle.Flex, selectedButton.resolvedStyle.display);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = selectedButton; selectedButton.SendEvent(submit); }
                yield return new WaitForSecondsRealtime(0.65f);
                Assert.AreEqual(12f, rt.Ui.DebugMapContinuousScale, 0.0001f,
                    "An explicit keyboard submit remains usable after pinch; it is not a pointer-gesture release.");
                rt.Ui.DebugReset();
            }
            finally
            {
                if (FrontierRuntime.Current != null) FrontierRuntime.Current.Document.panelSettings.targetTexture = null;
                ScreenMetrics.ClearVirtual();
                texture.Release();
                Object.Destroy(texture);
            }
        }

        [UnityTest]
        public IEnumerator Map_OrbitalEnvelopesRemainSeparatedAcrossContinuousScalesAndSelection()
        {
            ScreenMetrics.SetVirtual(1080, 2340);
            var texture = new RenderTexture(1080, 2340, 0);
            texture.Create();
            try
            {
                new GameObject("MapEnvelopeBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                rt.Document.panelSettings.targetTexture = texture;
                var systems = rt.State.universe.AuthoredPlanets.GroupBy(p => p.Star.Id).Select(g => g.First()).ToList();
                Assert.Greater(systems.Count, 1);
                rt.State.RecordMapDiscoveries(systems.Select(p => p.Star));
                foreach (var selection in systems.Take(2))
                {
                    rt.Ui.DebugMap(selection);
                    for (int i = 0; i < 10; i++) yield return null;
                    foreach (float scale in new[] { 1.1f, 2.5f, 3.999f, 4.001f, 7.999f, 8.001f, 12f })
                    {
                        rt.Ui.DebugMapContinuousZoom(scale);
                        for (int a = 0; a < systems.Count; a++)
                        {
                            float radiusA = rt.Ui.DebugMapSystemEnvelope(systems[a]);
                            var centerA = rt.Ui.DebugMapStarPoint(systems[a]);
                            foreach (var planet in rt.State.universe.PlanetsOf(systems[a].Star))
                                Assert.LessOrEqual(Vector2.Distance(centerA, rt.Ui.DebugMapPlanetPoint(planet)),
                                    radiusA + 0.01f, "Every actual orbital point stays inside its allocated envelope.");
                            for (int b = a + 1; b < systems.Count; b++)
                            {
                                float distance = Vector2.Distance(centerA, rt.Ui.DebugMapStarPoint(systems[b]));
                                float radii = radiusA + rt.Ui.DebugMapSystemEnvelope(systems[b]);
                                Assert.LessOrEqual(radii, distance * 0.72f + 0.02f,
                                    "Selected and neighboring orbit envelopes need visible separation at " + scale);
                                double dx = systems[a].Star.X - systems[b].Star.X;
                                double dy = systems[a].Star.Y - systems[b].Star.Y;
                                Assert.AreEqual(Math.Sqrt(dx * dx + dy * dy) * scale * 3f, distance, 0.05,
                                    "Chart spacing enlarges display distances only, with no center-dependent distortion.");
                            }
                        }
                    }
                    var planetBefore = rt.Ui.DebugMapPlanetPoint(selection);
                    yield return new WaitForSecondsRealtime(0.5f);
                    Assert.Less(Vector2.Distance(planetBefore, rt.Ui.DebugMapPlanetPoint(selection)), 0.01f,
                        "A new filtered/viewport worker result cannot resize orbital geometry.");
                }
                rt.Ui.DebugReset();
            }
            finally
            {
                if (FrontierRuntime.Current != null) FrontierRuntime.Current.Document.panelSettings.targetTexture = null;
                ScreenMetrics.ClearVirtual();
                texture.Release();
                Object.Destroy(texture);
            }
        }

        [UnityTest]
        public IEnumerator Map_RenderedRouteAndMovingShipUseActualPlanetEndpointsAcrossScales()
        {
            ScreenMetrics.SetVirtual(1080, 2340);
            var texture = new RenderTexture(1080, 2340, 0);
            texture.Create();
            try
            {
                new GameObject("MapPlanetRouteBootstrap").AddComponent<FrontierBootstrap>();
                float deadline = Time.realtimeSinceStartup + 30;
                while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
                var rt = FrontierRuntime.Current;
                Assert.IsNotNull(rt);
                rt.Document.panelSettings.targetTexture = texture;
                var source = rt.State.planet;
                rt.State.DebugSetShipLevel("jump", 3);
                GiveFullHazardPlating(rt.State);
                rt.State.backpack.Set(rt.Db.fuel.id, 10000);
                var remote = rt.State.universe.AuthoredPlanets.Where(p => p.Star.Key != source.Star.Key)
                    .OrderBy(p => Math.Pow(p.Star.X - source.Star.X, 2) + Math.Pow(p.Star.Y - source.Star.Y, 2)).First();
                rt.State.RecordMapDiscoveries(new[] { remote.Star });
                var local = rt.State.universe.PlanetsOf(source.Star).First(p => p.Id != source.Id);
                foreach (var destination in new[] { local, remote })
                {
                    rt.Ui.DebugMap(destination);
                    deadline = Time.realtimeSinceStartup + 15;
                    while (rt.Ui.DebugMapPreview == null && Time.realtimeSinceStartup < deadline) yield return null;
                    var plan = rt.Ui.DebugMapPreview;
                    Assert.IsNotNull(plan);
                    Assert.Greater(plan.legs.Length, 0, "Exercise real planner legs, not an endpoint-only stand-in.");
                    int fuel = plan.totalFuel, seconds = plan.totalSeconds;
                    foreach (float scale in new[] { 1f, 1.1f, 2.5f, 4f, 7.999f, 8.001f, 12f })
                    {
                        rt.Ui.DebugMapContinuousZoom(scale);
                        var first = rt.Ui.DebugMapRouteCurve(0);
                        var last = rt.Ui.DebugMapRouteCurve(plan.legs.Length - 1);
                        var start = first.At(0); var end = last.At(1);
                        Assert.Less(Vector2.Distance(new Vector2((float)start.x, (float)start.y),
                            rt.Ui.DebugMapPlanetPoint(source)), 0.01f, "Rendered route/ship departure is the source planet.");
                        Assert.Less(Vector2.Distance(new Vector2((float)end.x, (float)end.y),
                            rt.Ui.DebugMapPlanetPoint(destination)), 0.01f, "Rendered route/ship arrival is the selected planet.");
                        if (scale > 1f)
                            Assert.Greater(Vector2.Distance(new Vector2((float)end.x, (float)end.y),
                                rt.Ui.DebugMapStarPoint(destination)), 0.001f, "Visible orbital detail cannot terminate at the sun.");
                        for (int leg = 1; leg < plan.legs.Length; leg++)
                            Assert.Less((rt.Ui.DebugMapRouteCurve(leg - 1).At(1) -
                                rt.Ui.DebugMapRouteCurve(leg).At(0)).Length, 0.01, "Intermediate legs join without a ship teleport.");
                        Assert.AreEqual(fuel, plan.totalFuel);
                        Assert.AreEqual(seconds, plan.totalSeconds);
                    }
                }
                rt.Ui.DebugReset();
            }
            finally
            {
                if (FrontierRuntime.Current != null) FrontierRuntime.Current.Document.panelSettings.targetTexture = null;
                ScreenMetrics.ClearVirtual();
                texture.Release();
                Object.Destroy(texture);
            }
        }

        sealed class ScriptedFlight : ITravelMinigame
        {
            public readonly List<TravelRunRequest> requests = new List<TravelRunRequest>();
            public void Run(UnityEngine.UIElements.VisualElement host, TravelRunRequest request, Action<TravelRunResult> done)
            {
                requests.Add(request);
                done(new TravelRunResult { completed = request.legIndex == 0, quality = 1 });
            }
        }

        static void GiveFullHazardPlating(GameState state)
        {
            foreach (string upgrade in new[] { "hull_heat", "hull_cold", "hull_toxic", "hull_rad", "hull_void" })
                state.DebugSetShipLevel(upgrade, 3);
        }

        [UnityTest]
        public IEnumerator ColdStartupResumesTheExactHyperspaceRunPausedAndSettlesOnce()
        {
            var db = GameDatabase.Load();
            var state = new GameState(db, false);
            foreach (var upgrade in db.upgrades) state.DebugSetUpgrade(upgrade, upgrade.MaxLevel);
            state.backpack.Set(db.fuel.id, 100);
            var target = state.universe.Get("glacia");
            var plan = state.PlanRoute(target);
            Assert.IsTrue(plan.reachable);
            Assert.AreEqual(1, plan.LegCount);
            Assert.IsTrue(state.BeginTravelCheckpoint(plan, out string error), error);
            var checkpoint = state.PendingTravel.legs[0];
            Assert.IsTrue(SeedText.TryParse(checkpoint.seed, out ulong seed));
            var request = new TravelRunRequest { seed = seed, distanceLy = plan.legs[0].lengthLy,
                seconds = plan.legs[0].seconds, danger = target.Danger, tier = target.Tier };
            var tuning = new Frontier.Hyperspace.HyperspaceTuning();
            var ship = Frontier.Hyperspace.View.ShipStatsMapper.Map(Frontier.Hyperspace.View.ShipFamiliesFromGame.Read(state));
            var run = Frontier.Hyperspace.View.HyperspaceSetup.CreateRun(request, ship, tuning, false);
            checkpoint.replay = Frontier.Hyperspace.RunReplay.Attach(run, JsonUtility.ToJson(tuning));
            checkpoint.hasReplay = true;
            checkpoint.freeRevives = Mathf.Max(0, FrontierSettings.I.freeRevivesPerRun);
            for (int i = 0; i < 300; i++) run.Step(new Frontier.Hyperspace.PlayerInput(1.25f, -0.5f, false));
            Assert.AreEqual(Frontier.Hyperspace.RunState.Running, run.State);
            ulong digest = run.StateDigest();
            int fuel = state.Count(db.fuel), xp = state.xp, shards = state.ShardBalance;
            string origin = state.planet.Id;
            Assert.IsTrue(state.Save());
            new GameObject("ColdTravelBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            Frontier.Hyperspace.View.HyperspaceSession session = null;
            while (Time.realtimeSinceStartup < deadline && session == null)
            {
                session = Object.FindFirstObjectByType<Frontier.Hyperspace.View.HyperspaceSession>();
                yield return null;
            }
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime);
            Assert.IsNotNull(session, "Startup must reopen the saved leg through the real UI travel flow.");
            session.DebugFrozen = true;
            Assert.IsTrue(session.Paused, "Restoration must not restart combat before the player resumes.");
            Assert.AreEqual(digest, session.Run.StateDigest());
            Assert.AreEqual(origin, runtime.State.planet.Id);
            Assert.AreEqual(fuel, runtime.State.Count(db.fuel));
            Assert.AreEqual(xp, runtime.State.xp);
            Assert.AreEqual(shards, runtime.State.ShardBalance);
            Assert.IsTrue(runtime.Ui.IsTravelling);
            session.Resume();
            session.FinishTrip();
            yield return null;
            session.Close();
            deadline = Time.realtimeSinceStartup + 15;
            while (runtime.Ui.DebugBusy && Time.realtimeSinceStartup < deadline)
            {
                runtime.Ui.HandleBack();
                yield return null;
            }
            Assert.IsFalse(runtime.Ui.DebugBusy);
            Assert.AreEqual(target.Id, runtime.State.planet.Id);
            Assert.IsNull(runtime.State.PendingTravel);
            Assert.AreEqual(fuel - plan.totalFuel, runtime.State.Count(db.fuel));
            var restarted = new GameState(db, true);
            Assert.IsNull(restarted.PendingTravel);
            Assert.AreEqual(target.Id, restarted.planet.Id);
            Assert.AreEqual(runtime.State.Count(db.fuel), restarted.Count(db.fuel));
            Assert.AreEqual(xp, restarted.xp, "Finishing an unfinished leg must not grant run XP.");
        }

        [UnityTest]
        public IEnumerator InvalidInterruptedJourneyBlocksPlayUntilExplicitDiscard()
        {
            var db = GameDatabase.Load();
            var seedState = new GameState(db, false);
            foreach (var upgrade in db.upgrades) seedState.DebugSetUpgrade(upgrade, upgrade.MaxLevel);
            seedState.backpack.Set(db.fuel.id, 100);
            Assert.IsTrue(seedState.BeginTravelCheckpoint(seedState.PlanRoute(seedState.universe.Get("glacia")), out _));
            seedState.PendingTravel.version++;
            string origin = seedState.planet.Id;
            int fuel = seedState.Count(db.fuel), xp = seedState.xp;
            Assert.IsTrue(seedState.Save());
            new GameObject("InvalidTravelBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime);
            Assert.IsNotNull(runtime.State.PendingTravel);
            Assert.IsTrue(runtime.Ui.DebugBusy);
            var discard = runtime.Ui.DebugRoot.Q<Button>("travel-recovery-discard");
            Assert.IsNotNull(discard);
            Assert.IsNotNull(runtime.Ui.DebugRoot.Q("travel-recovery-error"));
            Assert.IsNull(Object.FindFirstObjectByType<Frontier.Hyperspace.View.HyperspaceSession>());
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = discard; discard.SendEvent(submit); }
            Assert.IsNull(runtime.Ui.DebugRoot.Q("travel-recovery-error"));
            Assert.IsFalse(runtime.Ui.DebugBusy);
            Assert.IsNull(runtime.State.PendingTravel);
            var restarted = new GameState(db, true);
            Assert.IsNull(restarted.PendingTravel);
            Assert.AreEqual(origin, restarted.planet.Id);
            Assert.AreEqual(fuel, restarted.Count(db.fuel));
            Assert.AreEqual(xp, restarted.xp);
        }

        [UnityTest]
        public IEnumerator TravelFlow_FliesEachLeg_PaysOnce_AndRefundsOnlyCompletedManualLegs()
        {
            new GameObject("TravelTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            GiveFullHazardPlating(rt.State);
            rt.State.DebugSetUpgrade(rt.Db.FindUpgrade("pack"), 2);
            rt.State.DebugSetUpgrade(rt.Db.FindUpgrade("fuel_tank"), 3);
            rt.State.backpack.Set(rt.Db.fuel.id, 200);
            Assert.LessOrEqual(rt.State.FuelTankUsed, rt.State.FuelTankSlots);
            var target = rt.State.universe.Get("cinder");
            var plan = rt.State.PlanRoute(target);
            Assert.IsTrue(plan.reachable);
            Assert.Greater(plan.LegCount, 1);
            var flight = new ScriptedFlight();
            var oldFactory = TravelMinigames.Create;
            try
            {
                TravelMinigames.Create = () => flight;
                rt.Planet.Zoom01 = 0;
                rt.Planet.MapZoomBlend = 1;
                rt.Camera.GetComponent<CameraFit>().SnapToView();
                rt.Ui.DebugStartTravel(target);
                Assert.IsTrue(rt.Ui.IsTravelling);
                var skipDeparture = rt.Ui.DebugRoot.Q<Button>("travel-skip-cinematic");
                Assert.IsNotNull(skipDeparture);
                Assert.AreEqual(200, rt.State.Count(rt.Db.fuel), "Skipping a visual must not pay for or grant a trip.");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = skipDeparture;
                    skipDeparture.SendEvent(submit);
                }
                deadline = Time.realtimeSinceStartup + 25;
                int arrivalSkips = 0;
                while (rt.Ui.DebugBusy && Time.realtimeSinceStartup < deadline)
                {
                    var skipArrival = rt.Ui.DebugRoot.Q<Button>("travel-skip-cinematic");
                    if (skipArrival != null && skipArrival != skipDeparture)
                    {
                        arrivalSkips++;
                        Assert.IsTrue(rt.Ui.HandleBack(), "Back skips only the arrival presentation.");
                    }
                    yield return null;
                }
                Assert.IsFalse(rt.Ui.DebugBusy, "travel did not finish");
                Assert.IsFalse(rt.Ui.IsTravelling);
                Assert.AreEqual(1f, rt.Planet.Zoom01, "Every completed journey restores the normal surface view.");
                Assert.AreEqual(0f, rt.Planet.MapZoomBlend, "Map camera pullback cannot leak through an arrival.");
                Vector3 arrivalCamera = rt.Camera.transform.position;
                Assert.Greater(arrivalCamera.z, -8f, "Arrival must not leave the camera at the super-zoomed-out map distance.");
                Assert.AreEqual(1, arrivalSkips);
                Assert.IsNull(rt.Ui.DebugRoot.Q<Button>("travel-skip-cinematic"));
                yield return null;
                Assert.AreEqual(arrivalCamera, rt.Camera.transform.position, "No manual zoom is needed to repair arrival framing.");
                Assert.IsNull(rt.Ui.GetComponentInChildren<ShipRig>());
                Assert.AreEqual(plan.LegCount, flight.requests.Count);
                Assert.AreEqual(target.Id, rt.State.planet.Id);
                for (int i = 0; i < plan.LegCount; i++)
                {
                    Assert.AreEqual(i, flight.requests[i].legIndex);
                    Assert.AreEqual(plan.LegCount, flight.requests[i].legCount);
                    Assert.AreEqual(plan.legs[i].toSystemId, flight.requests[i].toSystemId);
                    Assert.AreEqual(plan.legs[i].lengthLy, flight.requests[i].distanceLy);
                }
                int refund = rt.State.Rules.Refund(plan.legs[0].fuel, 1, false);
                Assert.AreEqual(200 - plan.totalFuel + refund, rt.State.Count(rt.Db.fuel));
                Assert.AreEqual(1, rt.State.world.Visits(target.Id));
                Assert.IsFalse(rt.State.saves.IsDirty, "arrival and its refund must persist together");
            }
            finally { TravelMinigames.Create = oldFactory; }
        }

        [UnityTest]
        public IEnumerator TravelFlow_AutopilotSkipsTheMinigame_AndPaysWithoutRefund()
        {
            new GameObject("AutoTestBootstrap").AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var rt = FrontierRuntime.Current;
            Assert.IsNotNull(rt);
            for (int i = 0; i < 10; i++) yield return null;
            GiveFullHazardPlating(rt.State);
            rt.State.backpack.Set(rt.Db.fuel.id, 100);
            var target = rt.State.universe.Get("glacia");
            var plan = rt.State.PlanRoute(target, true);
            var flight = new ScriptedFlight();
            var oldFactory = TravelMinigames.Create;
            float start = Time.realtimeSinceStartup;
            try
            {
                TravelMinigames.Create = () => flight;
                rt.Ui.DebugStartTravel(target, true);
                Assert.IsTrue(rt.Ui.IsTravelling, "Autopilot also owns the travel soundscape.");
                deadline = start + 30;
                while (rt.Ui.DebugBusy && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsFalse(rt.Ui.DebugBusy);
                Assert.IsFalse(rt.Ui.IsTravelling);
                Assert.AreEqual(target.Id, rt.State.planet.Id);
                Assert.AreEqual(0, flight.requests.Count);
                Assert.AreEqual(100 - plan.totalFuel, rt.State.Count(rt.Db.fuel));
                Assert.GreaterOrEqual(Time.realtimeSinceStartup - start, plan.totalSeconds);
            }
            finally { TravelMinigames.Create = oldFactory; }
        }

        [UnityTest]
        public IEnumerator TheAppComponent_WritesTheDebouncedSave_AfterAQuietSecond()
        {
            var host = new GameObject("TestBootstrap");
            host.AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime, "FrontierBootstrap did not publish a FrontierRuntime within 30 s");

            string file = Path.Combine(saveDir, "frontier_save.json");
            runtime.State.Flush();
            File.Delete(file);
            runtime.State.AddXp(3);
            yield return null;
            Assert.IsFalse(File.Exists(file), "nothing is written in the frame of the change");
            yield return new WaitForSecondsRealtime(1.6f);
            Assert.IsTrue(File.Exists(file), "the app component flushes after about a second of quiet");
            Assert.IsFalse(runtime.State.saves.IsDirty);
        }

        // Every biome, size class, ring and moon flag and every model key the generator can produce must build a planet and its surface
        // without errors (a Debug.LogError fails the test), and a generated world has the same on-screen size as a hand made one.
        [UnityTest]
        public IEnumerator GeneratedWorlds_OfEveryKind_Render()
        {
            var host = new GameObject("TestBootstrap");
            host.AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime, "FrontierBootstrap did not publish a FrontierRuntime within 30 s");

            var universe = runtime.State.universe;
            var worlds = new List<PlanetData>();
            var ids = new HashSet<string>();
            Action<PlanetData> add = p => { if (p != null && ids.Add(p.Id)) worlds.Add(p); };
            foreach (Frontier.Universe.Biome biome in Enum.GetValues(typeof(Frontier.Universe.Biome)))
                for (int skip = 0; skip < 2; skip++) add(universe.FindGenerated(biome, null, 0, skip, 3000));
            foreach (Frontier.Universe.SizeClass size in Enum.GetValues(typeof(Frontier.Universe.SizeClass))) add(universe.FindGenerated(null, size, 0, 0, 3000));
            add(universe.FindGenerated(d => d.HasRings, 0, 0, 3000));
            add(universe.FindGenerated(d => d.HasRings && d.Biome == Frontier.Universe.Biome.GasGiant, 0, 0, 3000));
            add(universe.FindGenerated(d => d.MoonCount >= 5, 0, 0, 3000));
            add(universe.FindGenerated(d => d.Weather == Frontier.Universe.Weather.Storm, 0, 0, 3000));
            foreach (string key in universe.Universe.Config.ModelKeys) add(universe.FindGenerated(d => d.ModelKey == key, 0, 0, 3000));
            foreach (var authored in universe.AuthoredPlanets) add(authored);
            Assert.GreaterOrEqual(worlds.Count, 40, "the sample must cover many kinds of world");

            int withRings = 0, withMoons = 0;
            foreach (var world in worlds)
            {
                runtime.State.DebugTeleport(world);
                runtime.Planet.Show(world, false);
                yield return null;
                Assert.AreEqual(world.Id, runtime.Planet.Current.Id);
                Assert.AreEqual(world.SurfaceRadius, runtime.Planet.SurfaceRadius(), 1e-4f, world.Id + ": the ground collider follows the world");
                if (!world.IsAuthored)
                    Assert.AreEqual(PlanetSO.StandardSurfaceRadius * ModelLibrary.GroundScale(world.ModelKey), runtime.Planet.SurfaceRadius(), 1e-4f, world.Id + ": standard radius scaled by the model's ground scale");
                Assert.AreEqual(world.BuildingSlots, runtime.Surface.SlotCount, world.Id);
                Assert.AreEqual(1f / world.WorldSize, world.StructureScale, 1e-5f);
                Assert.IsNotNull(runtime.Planet.Spin.Find("Core"), world.Id + ": the planet body was not built");
                int moons = 0;
                foreach (Transform child in runtime.Planet.Root) if (child.name == "MoonPivot") moons++;
                Assert.AreEqual(world.MoonCount, moons, world.Id + ": moons");
                if (world.HasRings) withRings++;
                if (moons > 0) withMoons++;
            }
            Assert.Greater(withRings, 2);
            Assert.Greater(withMoons, 10);

            // the star map and the debug page must cope with a generated current world, too
            var generated = universe.FindGenerated(Frontier.Universe.Biome.Oceanic, null, 0, 0, 3000);
            runtime.State.DebugTeleport(generated);
            runtime.Planet.Show(generated, false);
            yield return null;
            runtime.Ui.DebugMap(null, 0.5f);
            yield return null;
            runtime.Ui.DebugMenu("debug", true);
            yield return null;
            runtime.Ui.DebugReset();
            yield return null;
        }

        // The state moves to the destination before the planet view shows it. A destination with buildings on pads beyond the previous
        // world's pad count used to throw an IndexOutOfRangeException from the state's change event in between (a trip from a small world
        // to a big one the player had built on); any exception here fails the test.
        [UnityTest]
        public IEnumerator Travelling_ToABigWorldWithBuildingsOnHighPads_KeepsTheSurfaceConsistent()
        {
            var host = new GameObject("TestBootstrap");
            host.AddComponent<FrontierBootstrap>();
            float deadline = Time.realtimeSinceStartup + 30f;
            while (FrontierRuntime.Current == null && Time.realtimeSinceStartup < deadline) yield return null;
            var runtime = FrontierRuntime.Current;
            Assert.IsNotNull(runtime, "FrontierBootstrap did not publish a FrontierRuntime within 30 s");

            var gs = runtime.State;
            var home = gs.planet;
            var big = gs.universe.FindGenerated(null, Frontier.Universe.SizeClass.Colossal, 0, 0, 3000);
            Assert.IsNotNull(big, "the universe must offer a colossal world near home");
            Assert.Greater(big.BuildingSlots, home.BuildingSlots);
            var gunner = runtime.Db.StructureOfKind(StructureKind.Gunner);

            gs.DebugTeleport(big);
            runtime.Planet.Show(big, false);
            yield return null;
            int highPad = big.BuildingSlots - 1;
            Assert.IsNotNull(gs.DebugPlace(gunner, highPad));
            yield return null;
            Assert.AreEqual(1, runtime.Surface.TurretAnchors().Count);

            gs.DebugTeleport(home);
            runtime.Planet.Show(home, false);
            yield return null;
            Assert.AreEqual(0, runtime.Surface.TurretAnchors().Count);

            gs.DebugTeleport(big);
            yield return null;
            Assert.AreEqual(0, runtime.Surface.TurretAnchors().Count, "the surface keeps showing the world the planet view shows until it is told otherwise");
            runtime.Planet.Show(big, false);
            yield return null;
            var anchors = runtime.Surface.TurretAnchors();
            Assert.AreEqual(1, anchors.Count);
            Assert.AreEqual(highPad, anchors[0].Key.slot);
        }
    }
}
