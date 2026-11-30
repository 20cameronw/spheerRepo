using System.Collections;
using System.Threading.Tasks;
using Frontier.Services;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Frontier.Tests
{
    public class MinigameFlowTests
    {
        sealed class PauseProbeMinigame : Minigame
        {
            protected override string Title { get { return "PAUSE TEST"; } }
            protected override string Hint { get { return "Testing pause and abandon."; } }
            protected override void Build() { }
            protected override void BuildScene() { }
            protected override void Frame(float aspect) { }
            protected override void Tick(float dt) { }
            public bool InputAllowed { get { return CanInteract; } }
            public void Complete(float quality, int perfects, int total)
            {
                Finish(new MinigameResult { quality = quality, perfects = perfects, total = total });
            }
            public void RequestDoubleYield() { base.RequestDoubleYield(); }
        }

        sealed class NodeProbeMinigame : NodeGame
        {
            public NodeProbeMinigame(bool tree) : base(tree) { }
            public bool Ready { get { return stage != null && stage.root.Find("Node/Spot") != null; } }
            public GameObject Scene { get { return stage != null ? stage.gameObject : null; } }
            public void Advance(float seconds) { Tick(seconds); }
        }

        sealed class DrillProbeMinigame : DrillGame
        {
            public bool Ready { get { return stage != null && stage.root.Find("Rig/Spin") != null; } }
            public void LoseFocus() { stage.FocusLost?.Invoke(); }
        }

        // Unity's sealed pooled pointer events expose no public synthetic multi-touch setter.
        static void Touch(EventBase e, int id)
        {
            e.GetType().GetProperty("pointerId").SetValue(e, id);
            e.GetType().GetProperty("pointerType").SetValue(e, UnityEngine.UIElements.PointerType.touch);
        }
        static void Down(VisualElement target, int id)
        {
            using (var e = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0 }))
            { Touch(e, id); e.target = target; target.SendEvent(e); }
        }
        static void Up(VisualElement target, int id)
        {
            using (var e = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0 }))
            { Touch(e, id); e.target = target; target.SendEvent(e); }
        }
        static void Cancel(VisualElement target, int id)
        {
            using (var e = PointerCancelEvent.GetPooled())
            { Touch(e, id); e.target = target; target.SendEvent(e); }
        }
        static void Key(VisualElement target, KeyCode key, bool down)
        {
            var input = new Event { type = down ? EventType.KeyDown : EventType.KeyUp, keyCode = key };
            if (down)
            {
                using (var e = KeyDownEvent.GetPooled(input)) { e.target = target; target.SendEvent(e); }
            }
            else using (var e = KeyUpEvent.GetPooled(input)) { e.target = target; target.SendEvent(e); }
        }

        sealed class SiphonProbeMinigame : SiphonGame
        {
            public bool Ready { get { return CanInteract; } }
        }

        sealed class ExcavationProbeMinigame : ExcavationGame
        {
            public bool Ready { get { return CanInteract; } }
        }

        sealed class SalvageProbeMinigame : SalvageGame
        {
            public bool Ready { get { return CanInteract; } }
        }

        GameObject host;
        PanelSettings panel;
        VisualElement root;

        [SetUp]
        public void SetUp()
        {
            host = new GameObject("Minigame flow test UI");
            panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.scaleMode = PanelScaleMode.ConstantPixelSize;
            panel.themeStyleSheet = Resources.Load<ThemeStyleSheet>("Frontier/FrontierTheme");
            var doc = host.AddComponent<UIDocument>();
            doc.panelSettings = panel;
            root = doc.rootVisualElement;
            UiKit.ApplyStyles(root);
            root.style.width = 1080f;
            root.style.height = 1920f;
        }

        [TearDown]
        public void TearDown()
        {
            if (host != null) Object.Destroy(host);
            if (panel != null) Object.Destroy(panel);
        }

        IEnumerator WaitForResult()
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (root.Q("minigame-result") == null && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsNotNull(root.Q("minigame-result"), "The scheduled result must appear within five seconds.");
        }

        [UnityTest]
        public IEnumerator DrillRealControls_KeepTwoPointerOwnershipAndResetOnCancelPauseFocusAndFinish()
        {
            var game = new DrillProbeMinigame();
            game.Run(root, UiKit.Cyan, 10f, 0.5f, null);
            for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
            Assert.IsTrue(game.Ready);
            var pressure = root.Q("drill-pressure");
            var boost = root.Q("drill-boost");
            Down(pressure, 1); Down(boost, 2);
            Assert.IsTrue(game.DebugPressureHeld);
            Assert.IsTrue(game.DebugBoostHeld);
            game.DebugAdvanceInput(0.5f);
            Assert.IsTrue(game.DebugRun.Boosting);
            Assert.Greater(game.DebugRun.Progress, 0f);
            Up(pressure, 3);
            Assert.IsTrue(game.DebugPressureHeld, "An unrelated finger cannot release pressure.");
            Cancel(boost, 2);
            Assert.IsFalse(game.DebugBoostHeld);
            Assert.IsTrue(game.DebugPressureHeld);
            using (var lost = PointerCaptureOutEvent.GetPooled(pressure, null, 1))
            {
                lost.target = pressure; pressure.SendEvent(lost);
            }
            Assert.IsFalse(game.DebugPressureHeld, "Capture loss must cancel only its owned action.");
            Down(pressure, 1);
            Down(boost, 2); Up(pressure, 1);
            Assert.IsFalse(game.DebugPressureHeld);
            Assert.IsTrue(game.DebugBoostHeld, "Releasing pressure must not release boost.");
            game.Pause();
            Assert.IsFalse(game.DebugBoostHeld);
            float time = game.DebugRun.Elapsed;
            game.DebugAdvanceInput(1f);
            Assert.AreEqual(time, game.DebugRun.Elapsed);
            game.Resume();
            Assert.IsFalse(game.DebugPressureHeld);
            Key(pressure, KeyCode.Space, true); Key(boost, KeyCode.LeftShift, true);
            Assert.IsTrue(game.DebugPressureHeld); Assert.IsTrue(game.DebugBoostHeld);
            game.LoseFocus();
            Assert.IsTrue(game.IsPaused);
            Assert.IsFalse(game.DebugPressureHeld); Assert.IsFalse(game.DebugBoostHeld);
            game.Resume();
            Key(pressure, KeyCode.Space, true);
            Assert.IsFalse(game.DebugPressureHeld, "A still-held/repeating key cannot restart after focus loss.");
            Key(pressure, KeyCode.Space, false); Key(boost, KeyCode.LeftShift, false);
            Key(pressure, KeyCode.Space, true); Key(boost, KeyCode.LeftShift, true);
            Assert.IsTrue(game.DebugPressureHeld); Assert.IsTrue(game.DebugBoostHeld);
            game.DebugComplete(0.8f, 1, 1);
            Assert.IsFalse(game.DebugPressureHeld); Assert.IsFalse(game.DebugBoostHeld);
            Down(pressure, 1);
            Assert.IsFalse(game.DebugPressureHeld);
            root.Clear();
        }

        [UnityTest]
        public IEnumerator MiningOreHasDistinctVolumeAndDrillingDebrisIsBoundedAndPauses()
        {
            var game = new VeinGame();
            game.Run(root, UiKit.Cyan, 1f, 0.5f, null);
            for (int frame = 0; frame < 120 && !game.DebugReady; frame++) yield return null;
            Assert.IsTrue(game.DebugReady);
            game.DebugAdvance(0f);
            int richCells = 0, normalCells = 0;
            for (int row = 0; row < 6; row++)
                for (int column = 0; column < VeinHarvestRun.Columns; column++)
                {
                    var cell = game.DebugScene.Find("VeinCell_" + row + "_" + column);
                    var crown = cell.Find("RichCrystalCrown");
                    var seams = cell.Find("NormalOreInclusions");
                    int value = game.DebugRun.Cell(game.DebugRun.Depth + row, column);
                    Assert.AreEqual(value == 3, crown.gameObject.activeSelf);
                    Assert.AreEqual(value == 1, seams.gameObject.activeSelf);
                    if (value == 3)
                    {
                        richCells++;
                        Assert.Greater(crown.GetComponent<MeshFilter>().sharedMesh.bounds.size.y, 0.5f);
                        var material = crown.GetComponent<Renderer>().sharedMaterial;
                        Assert.Greater(material.GetColor("_BaseColor").r, 0.9f, "Rich ore uses a distinct gold palette.");
                    }
                    else if (value == 1)
                    {
                        normalCells++;
                        Assert.AreEqual(3, seams.childCount);
                        Assert.Greater(cell.GetComponent<MeshFilter>().sharedMesh.bounds.size.z, 0.4f);
                    }
                }
            Assert.Greater(richCells, 0);
            Assert.Greater(normalCells, 0);
            game.DebugAdvance(0.1f);
            var chip = game.DebugScene.Find("DrillingChip_0");
            Assert.IsTrue(chip.gameObject.activeSelf, "Drilling continuously ejects visible mesh chips.");
            int oldDepth = game.DebugRun.Depth;
            game.DebugAdvance(1.4f);
            Assert.Greater(game.DebugRun.Depth, oldDepth);
            Assert.IsTrue(game.DebugScene.Find("DrillingChip_8").gameObject.activeSelf, "Breaking a row emits a larger chip burst.");
            int chipCount = 0;
            foreach (Transform child in game.DebugScene)
                if (child.name.StartsWith("DrillingChip_", System.StringComparison.Ordinal)) chipCount++;
            Assert.AreEqual(32, chipCount, "Debris reuses a fixed pool rather than growing during the run.");
            game.Pause();
            var position = chip.localPosition;
            game.DebugAdvance(1f);
            Assert.AreEqual(position, chip.localPosition);
            root.Clear();
        }

        [UnityTest]
        public IEnumerator MiningSpeedAndSiphonVent_ChangeLiveSimulationAndResetOnPause()
        {
            var mine = new VeinGame();
            mine.Run(root, UiKit.Cyan, 1f, 0.5f, null);
            for (int frame = 0; frame < 120 && !mine.DebugReady; frame++) yield return null;
            Assert.IsTrue(mine.DebugReady);
            Assert.IsNull(root.Q("vein-brake"));
            var speed = root.Q("vein-speed");
            float start = mine.DebugRun.Progress;
            Down(speed, 1); mine.DebugAdvance(0.2f);
            float fast = mine.DebugRun.Progress - start;
            Up(speed, 1); mine.DebugAdvance(0.2f);
            float normal = mine.DebugRun.Progress - start - fast;
            Assert.AreEqual(normal * 2f, fast, 0.0001f);
            Down(speed, 1); mine.Pause(); mine.Resume(); mine.DebugAdvance(0f);
            Assert.IsFalse(mine.DebugRun.Boosting);
            Key(speed, KeyCode.Space, true);
            mine.DebugAdvance(0f);
            Assert.IsTrue(mine.DebugRun.Boosting);
            Key(speed, KeyCode.Space, false);
            mine.DebugAdvance(0f);
            Assert.IsFalse(mine.DebugRun.Boosting);
            root.Clear();

            var siphon = new SiphonProbeMinigame();
            siphon.Run(root, UiKit.Cyan, 1f, 0.5f, null);
            for (int frame = 0; frame < 120 && !siphon.Ready; frame++) yield return null;
            Assert.IsTrue(siphon.Ready);
            siphon.DebugPump();
            var vent = root.Q("siphon-vent");
            Down(vent, 1); siphon.DebugAdvance(0.3f);
            Assert.AreEqual(0.13f, siphon.DebugRun.Pressure, 0.0001f);
            siphon.DebugPump();
            Assert.AreEqual(1, siphon.DebugRun.Pulses);
            Up(vent, 1); siphon.DebugAdvance(0f); siphon.DebugPump();
            Assert.AreEqual(2, siphon.DebugRun.Pulses);
            Down(vent, 1); siphon.Pause(); siphon.Resume(); siphon.DebugAdvance(0f);
            Assert.IsFalse(siphon.DebugRun.Venting);
            root.Clear();
        }

        [UnityTest]
        public IEnumerator ChopTimingControls_SwingFromBarNotPointerLocationAndFreezeWhilePaused()
        {
            var game = new NodeProbeMinigame(true);
            game.Run(root, UiKit.Cyan, 1f, 0.5f, null);
            for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
            Assert.IsTrue(game.Ready);
            Assert.IsNotNull(root.Q("chop-timing"));
            int swings = game.DebugRun.Swings;
            Key(root.Q("chop-swing"), KeyCode.Space, true);
            Assert.AreEqual(swings + 1, game.DebugRun.Swings);
            game.Advance(game.DebugRun.SwingSeconds);
            Key(root.Q("chop-swing"), KeyCode.Space, true);
            Assert.AreEqual(swings + 1, game.DebugRun.Swings, "Key repeats must not auto-swing.");
            Key(root.Q("chop-swing"), KeyCode.Space, false);
            Key(root.Q("chop-swing"), KeyCode.Space, true);
            Assert.AreEqual(swings + 2, game.DebugRun.Swings);
            game.Pause();
            float marker = game.DebugRun.Marker;
            game.DebugTimedSwing();
            Assert.AreEqual(marker, game.DebugRun.Marker);
            Assert.AreEqual(swings + 2, game.DebugRun.Swings);
            root.Clear();
        }

        [UnityTest]
        public IEnumerator SalvageRealTether_ReleaseCapturesOnceButCancelAndPauseDoNotSpend()
        {
            var game = new SalvageProbeMinigame();
            int callbacks = 0;
            game.Run(root, UiKit.Cyan, 1f, 0.5f, r => callbacks++);
            for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
            Assert.IsTrue(game.Ready);
            var tether = root.Q("salvage-tether");
            game.DebugSelect(0); Down(tether, 1); game.DebugAdvance(0.8f);
            Assert.IsTrue(game.DebugRun.TetherReady);
            Assert.IsTrue(game.DebugTetherIsVolume, "Tether cannot be a subpixel billboard.");
            Assert.Greater(game.DebugTetherLength, 0.3f);
            Assert.GreaterOrEqual(game.DebugTetherWidth, 0.1f);
            Cancel(tether, 1); game.DebugAdvance(0f);
            Assert.AreEqual(0, game.DebugRun.Casts);
            game.DebugSelect(0); Down(tether, 1); game.DebugAdvance(0.8f);
            game.Pause(); game.Resume(); game.DebugAdvance(0f);
            Assert.AreEqual(0, game.DebugRun.Casts);
            for (int target = 0; target < SalvageHarvestRun.TargetCount; target++)
            {
                game.DebugSelect(target);
                Down(tether, 1); game.DebugAdvance(0.8f);
                Up(tether, 1); game.DebugAdvance(0f);
                Up(tether, 1); game.DebugAdvance(0f);
            }
            Assert.AreEqual(6, game.DebugRun.Casts);
            Assert.AreEqual(6, game.DebugRun.Captured);
            yield return WaitForResult();
            game.ContinueResult(); game.ContinueResult();
            Assert.AreEqual(1, callbacks);
        }

        [UnityTest]
        public IEnumerator HapticsHost_UnsubscribesWhenDisabledAndDestroyed()
        {
            var feedbackHost = new GameObject("Harvest haptics lifecycle test");
            var feedback = feedbackHost.AddComponent<HarvestHaptics>();
            Assert.IsFalse(HarvestHaptics.IsSupported, "Editor haptics must stay unsupported.");
            feedback.enabled = false;
            HarvestFeedback.Play(HarvestCue.Perfect, MinigameKind.Chop);
            feedback.enabled = true;
            Object.Destroy(feedbackHost);
            yield return null;
            Assert.IsFalse(HarvestHaptics.IsSupported);
            HarvestFeedback.Play(HarvestCue.Complete, MinigameKind.Chop);
        }

        [UnityTest]
        public IEnumerator InputGate_BlocksUnreadyPausedFinishedAndDetachedGames()
        {
            var game = new PauseProbeMinigame();
            game.Run(root, UiKit.Cyan, 1f, 0.2f, null);
            Assert.IsFalse(game.InputAllowed, "Input must wait for the 3D scene.");
            for (int frame = 0; frame < 120 && !game.InputAllowed; frame++) yield return null;
            Assert.IsTrue(game.InputAllowed);
            game.Pause();
            Assert.IsFalse(game.InputAllowed);
            game.Resume();
            Assert.IsTrue(game.InputAllowed);
            game.Complete(1f, 1, 1);
            Assert.IsFalse(game.InputAllowed);
            root.Clear();
            Assert.IsFalse(game.InputAllowed);
        }

        [UnityTest]
        public IEnumerator PauseUi_ResumesAndConfirmsAbandonWithoutReward()
        {
            var game = new PauseProbeMinigame();
            int callbacks = 0;
            MinigameResult result = default;
            game.Run(root, UiKit.Cyan, 1f, 0.2f, r => { callbacks++; result = r; });
            yield return null;
            Assert.IsNotNull(root.Q<Button>("minigame-pause"));

            game.Pause();
            Assert.IsTrue(game.IsPaused);
            Assert.IsNotNull(root.Q<Button>("minigame-resume"));

            game.Resume();
            Assert.IsFalse(game.IsPaused);

            game.Pause();
            game.RequestAbandon();
            Assert.IsNotNull(root.Q<Button>("minigame-keep-playing"));
            Assert.IsNotNull(root.Q<Button>("minigame-confirm-abandon"));
            game.CancelAbandon();
            Assert.IsNotNull(root.Q<Button>("minigame-resume"));
            game.RequestAbandon();
            game.ConfirmAbandon();
            float deadline = Time.realtimeSinceStartup + 3f;
            while (callbacks == 0 && Time.realtimeSinceStartup < deadline) yield return null;

            Assert.AreEqual(1, callbacks);
            Assert.IsTrue(result.abandoned);
            Assert.AreEqual(0f, result.quality);
            Assert.IsNull(root.Q("minigame-pause-layer"));
        }

        [UnityTest]
        public IEnumerator SharedPanelMotionUsesTransformsAndSettlesWithoutMovingLayout()
        {
            yield return null;
            var modal = new FrontierModal();
            var popup = new FrontierPopup();
            var toast = new FrontierToast { Text = "Saved" };
            var initialOffsets = new System.Collections.Generic.Dictionary<VisualElement, float>();
            foreach (var element in new VisualElement[] { modal, popup, toast })
            {
                Assert.AreNotEqual(0, element.usageHints & UsageHints.DynamicTransform);
                element.RegisterCallbackOnce<GeometryChangedEvent>(e =>
                    initialOffsets[element] = element.resolvedStyle.translate.y);
                root.Add(element);
                Assert.IsTrue(element.ClassListContains("fr-surface-enter-start"));
            }
            float deadline = Time.realtimeSinceStartup + 3f;
            while (toast.ClassListContains("fr-surface-enter-start") && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return new WaitForSecondsRealtime(0.2f);
            yield return null;
            Assert.AreEqual(16f, initialOffsets[modal], 0.01f);
            Assert.AreEqual(6f, initialOffsets[popup], 0.01f);
            Assert.AreEqual(-8f, initialOffsets[toast], 0.01f);
            foreach (var element in new VisualElement[] { modal, popup, toast })
            {
                Assert.IsFalse(element.ClassListContains("fr-surface-enter-start"));
                Assert.AreEqual(0f, element.resolvedStyle.translate.y, 0.01f);
                Assert.AreEqual(1f, element.resolvedStyle.opacity, 0.001f);
            }
        }

        [UnityTest]
        public IEnumerator BackPausesResumesAndCancelsAbandonWithoutCollecting()
        {
            var game = new PauseProbeMinigame();
            int callbacks = 0;
            game.Run(root, UiKit.Cyan, 1f, 0.2f, r => callbacks++);
            yield return null;
            Assert.IsTrue(game.HandleBack());
            Assert.IsTrue(game.IsPaused);
            game.RequestAbandon();
            game.HandleBack();
            Assert.IsTrue(game.IsPaused);
            Assert.IsNull(root.Q<Button>("minigame-confirm-abandon"));
            game.HandleBack();
            Assert.IsFalse(game.IsPaused);
            game.Complete(0.8f, 8, 10);
            yield return WaitForResult();
            game.HandleBack();
            Assert.AreEqual(0, callbacks);
            Assert.IsNotNull(root.Q("minigame-result"));
            game.ContinueResult();
            Assert.AreEqual(1, callbacks);
        }

        [UnityTest]
        public IEnumerator ResultScreen_ShowsGradeAndWaitsForCollectAction()
        {
            var game = new PauseProbeMinigame();
            int callbacks = 0;
            MinigameResult result = default;
            game.Run(root, UiKit.Cyan, 1f, 0.2f, r => { callbacks++; result = r; },
                resultDetails: _ =>
                {
                    var details = UiKit.Div();
                    details.Add(UiKit.Text("10 Wood", "fr-minigame-result-yield-label"));
                    return details;
                });
            yield return null;

            game.Complete(0.91f, 9, 10);
            yield return WaitForResult();

            Assert.AreEqual(0, callbacks, "Rewards must not be collected before the player acknowledges the result.");
            Assert.AreEqual("Grade S", root.Q<Label>(className: "fr-minigame-result-grade").text);
            Assert.AreEqual("Perfect hits  9 / 10", root.Q<Label>(className: "fr-minigame-result-detail").text);
            var panel = root.Q("minigame-result");
            var context = panel.Q("minigame-result-context");
            Assert.IsNotNull(context);
            Assert.Less(panel.IndexOf(context), panel.IndexOf(panel.Q<Label>(className: "fr-minigame-result-grade")),
                "The earned haul should lead the result summary.");
            var collect = root.Q<Button>("minigame-collect-resources");
            Assert.IsNotNull(collect);
            Assert.IsTrue(collect.ClassListContains("fr-btn-primary"));
            game.ContinueResult();

            Assert.AreEqual(1, callbacks);
            Assert.AreEqual(0.91f, result.quality, 0.0001f);
            Assert.IsFalse(result.abandoned);
            Assert.IsNull(root.Q("minigame-result"));
            game.ContinueResult();
            Assert.AreEqual(1, callbacks, "The result handoff must only run once.");
        }

        [UnityTest]
        public IEnumerator ResultScreen_AppliesOnlyACompletedDoubleYieldOffer()
        {
            var game = new PauseProbeMinigame();
            MinigameResult result = default;
            game.Run(root, UiKit.Cyan, 1f, 0.2f, r => result = r,
                () => Task.FromResult(ServiceResult<RewardedAdResult>.Success(
                    new RewardedAdResult(true, "double-yield"))),
                _ => true);
            yield return null;
            game.Complete(0.8f, 8, 10);
            yield return WaitForResult();
            Assert.IsNotNull(root.Q<Button>("minigame-double-yield"));

            game.RequestDoubleYield();
            Assert.AreEqual("BONUS UNLOCKED", root.Q<Button>("minigame-double-yield").text);
            Assert.IsTrue(root.Q<Button>("minigame-collect-resources").enabledSelf);
            game.ContinueResult();
            Assert.IsTrue(result.rewardedDoubleYield);
        }

        [UnityTest]
        public IEnumerator ResultScreen_DisablesDoubleYieldWithReasonWhenCallerRejectsTheOffer()
        {
            var game = new PauseProbeMinigame();
            game.Run(root, UiKit.Cyan, 1f, 0.2f, null,
                () => Task.FromResult(ServiceResult<RewardedAdResult>.Success(
                    new RewardedAdResult(true, "double-yield"))),
                _ => false);
            yield return null;
            game.Complete(0.8f, 8, 10);
            yield return WaitForResult();
            var offer = root.Q<Button>("minigame-double-yield");
            Assert.IsNotNull(offer, "The offer stays visible so the player learns why it is unavailable.");
            Assert.IsFalse(offer.enabledSelf);
            var collect = root.Q<Button>("minigame-collect-resources");
            Assert.IsTrue(collect.ClassListContains("fr-btn-primary"));
            Assert.IsTrue(offer.ClassListContains("fr-minigame-optional-offer"));
            Assert.Less(offer.parent.IndexOf(collect), offer.parent.IndexOf(offer),
                "Normal collection is the first and strongest result action.");
            Assert.AreEqual(UiText.Get("reward.harvest-space"), root.Q<Label>("minigame-double-yield-status").text);
            Assert.IsTrue(collect.enabledSelf);
        }

        [UnityTest]
        public IEnumerator ResultScreen_MapsQualityToGradeThresholds()
        {
            var qualities = new[] { 0.9f, 0.75f, 0.55f, 0.54f };
            var grades = new[] { "Grade S", "Grade A", "Grade B", "Grade C" };

            for (int i = 0; i < qualities.Length; i++)
            {
                var game = new PauseProbeMinigame();
                game.Run(root, UiKit.Cyan, 1f, 0.2f, null);
                yield return null;

                game.Complete(qualities[i], 0, 0);
                yield return WaitForResult();

                Assert.AreEqual(grades[i], root.Q<Label>(className: "fr-minigame-result-grade").text);
                game.ContinueResult();
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator VeinMiningSteersPausesAndHandsOffOneReward()
        {
            var game = new VeinGame();
            int callbacks = 0;
            game.Run(root, UiKit.Cyan, 1f, 0.2f, _ => callbacks++);
            for (int frame = 0; frame < 120 && !game.DebugReady; frame++) yield return null;
            Assert.IsTrue(game.DebugReady);
            var right = root.Q<Button>("vein-right");
            Assert.IsNotNull(right);
            int column = game.DebugRun.Column;
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = right; right.SendEvent(submit); }
            Assert.AreEqual(column + 1, game.DebugRun.Column);
            game.Pause();
            int depth = game.DebugRun.Depth;
            game.DebugAdvance(5);
            Assert.AreEqual(depth, game.DebugRun.Depth, "pausing freezes the new game");
            game.Resume();
            game.DebugAdvance(100);
            yield return WaitForResult();
            game.ContinueResult();
            game.ContinueResult();
            Assert.AreEqual(1, callbacks);
        }

        [UnityTest]
        public IEnumerator ChopAndMineBots_UseLiveRulesThroughStageBreaksAndResultHandoff()
        {
            foreach (bool tree in new[] { true, false })
            {
                var game = new NodeProbeMinigame(tree);
                int callbacks = 0;
                MinigameResult result = default;
                game.Run(root, UiKit.Cyan, 1f, 0.2f, r => { callbacks++; result = r; });
                for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
                Assert.IsTrue(game.Ready, "The rendered node scene must be ready before bot input.");
                var scene = game.Scene;
                Assert.IsNotNull(root.Q("minigame-tool-feedback"));

                game.Pause();
                for (int hit = 0; hit < 20; hit++) game.DebugStrike(HarvestStrike.Perfect);
                game.Resume();

                // 3 HP per stage at this difficulty; each perfect swing deals 1.7.
                for (int hit = 0; hit < 8; hit++)
                {
                    game.DebugStrike(HarvestStrike.Perfect);
                    if (hit < 7)
                    {
                        Assert.AreEqual(UiText.Get(tree ? "harvest.chop.result.perfect" : "harvest.state.recovering"),
                            root.Q<Label>("minigame-tool-state").text);
                        game.Advance(0.6f);
                        Assert.AreEqual("READY", root.Q<Label>("minigame-tool-state").text);
                    }
                }
                yield return WaitForResult();
                Assert.IsNotNull(root.Q("minigame-result"));
                StringAssert.StartsWith("Perfect hits", root.Q<Label>(className: "fr-minigame-result-detail").text);
                Assert.AreEqual(0, callbacks);
                Assert.IsTrue(scene == null, "The 3D stage must be released while awaiting collection.");
                game.ContinueResult();
                game.ContinueResult();
                Assert.AreEqual(1, callbacks);
                Assert.AreEqual(8, result.total, "Paused input must not count as swings.");
                Assert.AreEqual(8, result.perfects);
                Assert.AreEqual(1f, result.quality);
                Assert.IsFalse(result.abandoned);
            }
        }

        [UnityTest]
        public IEnumerator DrillBot_UsesPressureAndContactThroughResultHandoff()
        {
            var game = new DrillProbeMinigame { toolDamage = 8f };
            int callbacks = 0;
            MinigameResult result = default;
            game.Run(root, UiKit.Cyan, 1f, 0.2f, r => { callbacks++; result = r; });
            for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
            Assert.IsTrue(game.Ready);

            game.Pause();
            float elapsed = game.DebugRun.Elapsed;
            game.DebugAdvance(0.05f, true);
            Assert.AreEqual(elapsed, game.DebugRun.Elapsed, "Paused debug input must not advance the live drill.");
            game.Resume();
            for (int frame = 0; frame < 1800 && !game.DebugRun.Completed; frame++)
                game.DebugAdvance(1f / 60f, game.DebugRun.Pressure < game.DebugRun.BandCenter - 0.02f);
            Assert.IsTrue(game.DebugRun.Completed, "The live pressure bot must complete within 30 simulated seconds.");
            yield return WaitForResult();
            Assert.IsNotNull(root.Q("minigame-result"));
            StringAssert.StartsWith("Seconds on target", root.Q<Label>(className: "fr-minigame-result-detail").text);
            Assert.AreEqual(0, callbacks);
            game.ContinueResult();
            game.ContinueResult();
            Assert.AreEqual(1, callbacks);
            Assert.AreEqual(game.DebugRun.Quality, result.quality);
            Assert.AreEqual(Mathf.RoundToInt(game.DebugRun.InBandSeconds), result.perfects);
            Assert.AreEqual(Mathf.Max(1, Mathf.RoundToInt(game.DebugRun.Elapsed)), result.total);
            Assert.IsFalse(result.abandoned);
        }

        [UnityTest]
        public IEnumerator SiphonBot_UsesLiveWindowsAndPauseGateThroughCollection()
        {
            var game = new SiphonProbeMinigame();
            int callbacks = 0;
            MinigameResult result = default;
            game.Run(root, UiKit.Cyan, 1f, 0.5f, r => { callbacks++; result = r; });
            for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
            Assert.IsTrue(game.Ready);
            game.Pause();
            game.DebugPump();
            game.DebugAdvance(1f);
            Assert.AreEqual(0, game.DebugRun.Pulses);
            game.Resume();
            for (int frame = 0; frame < 5400 && !game.DebugRun.Completed; frame++)
            {
                game.DebugAdvance(1f / 60f);
                if (Mathf.Abs(game.DebugRun.Needle - game.DebugRun.Target) < game.DebugRun.BandWidth * 0.2f)
                {
                    game.DebugPump();
                    if (game.DebugRun.Cooldown > 0f)
                        Assert.AreEqual("RECOVERING", root.Q<Label>("minigame-tool-state").text);
                }
            }
            Assert.IsTrue(game.DebugRun.Completed);
            yield return WaitForResult();
            StringAssert.StartsWith("Perfect pumps", root.Q<Label>(className: "fr-minigame-result-detail").text);
            Assert.AreEqual(0, callbacks);
            game.ContinueResult();
            game.ContinueResult();
            Assert.AreEqual(1, callbacks);
            Assert.AreEqual(7, result.perfects);
            Assert.AreEqual(7, result.total);
            Assert.AreEqual(game.DebugRun.Quality, result.quality);
        }

        [UnityTest]
        public IEnumerator ExcavationBot_ResetsGridAndFinishesOnlyAfterThreeSeams()
        {
            var game = new ExcavationProbeMinigame();
            int callbacks = 0;
            MinigameResult result = default;
            game.Run(root, UiKit.Cyan, 1f, 0.5f, r => { callbacks++; result = r; });
            for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
            Assert.IsTrue(game.Ready);
            game.Pause();
            game.DebugPing(game.DebugRun.Target);
            Assert.AreEqual(0, game.DebugRun.Pings);
            game.Resume();
            for (int seam = 0; seam < 3; seam++)
            {
                int target = game.DebugRun.Target;
                int wrong = (target + 1) % 9;
                game.DebugPing(wrong);
                Assert.IsFalse(root.Q<Button>("excavate-cell-" + wrong).enabledSelf);
                game.DebugPing(target);
                if (seam < 2)
                {
                    Assert.IsTrue(root.Q<Button>("excavate-cell-" + wrong).enabledSelf);
                    Assert.AreEqual("PING", root.Q<Button>("excavate-cell-" + wrong).text,
                        "A new seam must not retain the old seam's echo clues.");
                }
            }
            yield return WaitForResult();
            StringAssert.StartsWith("Seams uncovered", root.Q<Label>(className: "fr-minigame-result-detail").text);
            Assert.AreEqual(0, callbacks);
            game.ContinueResult();
            game.ContinueResult();
            Assert.AreEqual(1, callbacks);
            Assert.AreEqual(3, result.perfects);
            Assert.AreEqual(3, result.total);
            Assert.AreEqual(1f, result.quality);
        }

        [UnityTest]
        public IEnumerator SalvageBot_RejectsPausedAndDuplicateCastsThenCollectsOnce()
        {
            var game = new SalvageProbeMinigame();
            int callbacks = 0;
            MinigameResult result = default;
            game.Run(root, UiKit.Cyan, 1f, 0.5f, r => { callbacks++; result = r; });
            for (int frame = 0; frame < 120 && !game.Ready; frame++) yield return null;
            Assert.IsTrue(game.Ready);
            game.Pause();
            game.DebugCast(0);
            Assert.AreEqual(0, game.DebugRun.Casts);
            game.Resume();
            for (int target = 0; target < 6; target++)
            {
                game.DebugCast(target);
                game.DebugCast(target);
            }
            yield return WaitForResult();
            StringAssert.StartsWith("Caches recovered", root.Q<Label>(className: "fr-minigame-result-detail").text);
            Assert.AreEqual(0, callbacks);
            game.ContinueResult();
            game.ContinueResult();
            Assert.AreEqual(1, callbacks);
            Assert.AreEqual(6, game.DebugRun.Casts);
            Assert.AreEqual(6, result.perfects);
            Assert.AreEqual(6, result.total);
            Assert.AreEqual(1f, result.quality);
        }
    }
}
