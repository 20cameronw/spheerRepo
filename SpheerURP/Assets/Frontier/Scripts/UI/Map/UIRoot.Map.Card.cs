using System.Collections.Generic;
using Frontier.Universe;
using UnityEngine;
using UnityEngine.UIElements;

namespace Frontier
{
    public partial class UIRoot
    {
        string mapCardFor;

        void BuildMapCard()
        {
            if (mapView == null) return;
            float oldScroll = 0;
            if (mapCard != null)
            {
                var old = mapCard.Q<ScrollView>();
                if (old != null && selected != null && mapCardFor == selected.Id) oldScroll = old.scrollOffset.y;
                mapCard.RemoveFromHierarchy();
            }
            var planet = selected ?? gs.planet;
            mapCardFor = planet.Id;
            bool surveyed = Surveyed(planet.Star), here = planet.Id == gs.planet.Id;
            mapCard = UiKit.Div("fr-map-card");
            mapCard.style.maxHeight = Length.Percent(40);
            UiKit.SetAccent(mapCard, UiKit.Ui(planet.Rim));
            var header = UiKit.Div("fr-row");
            header.style.alignItems = Align.FlexStart;
            var identity = UiKit.Div("fr-card-text");
            var title = UiKit.Text(planet.Name, "fr-h2", UiKit.Ui(planet.Rim));
            title.style.whiteSpace = WhiteSpace.Normal;
            identity.Add(title);
            var subtitle = UiKit.Text(UiText.Get("map.world.subtitle", planet.Star.Name, planet.BiomeName, planet.SizeName), "fr-tiny", UiKit.Muted);
            subtitle.style.whiteSpace = WhiteSpace.Normal;
            identity.Add(subtitle);
            if (!here)
            {
                var destinationResources = UiKit.Div("fr-row-wrap");
                destinationResources.name = "map-destination-resource-preview";
                destinationResources.style.marginTop = UiKit.Space.S4;
                if (surveyed)
                {
                    destinationResources.Add(UiKit.Text(UiText.Get("map.destination.resources"), "fr-tiny", UiKit.Cyan));
                    var seenResources = new HashSet<string>();
                    var resources = new List<ResourceSO>();
                    foreach (var deposit in planet.Descriptor.Deposits)
                    {
                        var resource = gs.db.FindResource(deposit.ResourceId);
                        if (resource == null || !seenResources.Add(resource.id)) continue;
                        resources.Add(resource);
                    }
                    if (resources.Count > 0)
                    {
                        var chip = ResourceIconChip(resources[0], resources[0].LocalizedName);
                        chip.name = "map-destination-resource-" + resources[0].id;
                        destinationResources.Add(chip);
                        if (resources.Count > 1)
                        {
                            var more = UiKit.Text(UiText.Get("map.destination.more", resources.Count - 1), "fr-tiny", UiKit.Muted);
                            more.name = "map-destination-resource-more";
                            destinationResources.Add(more);
                        }
                    }
                    if (destinationResources.childCount > 1) identity.Add(destinationResources);
                }
                else
                {
                    var unknown = UiKit.Text(UiText.Get("map.unsurveyed"), "fr-tiny", UiKit.Muted);
                    unknown.name = "map-destination-resource-unknown";
                    identity.Add(unknown);
                }
            }
            header.Add(identity);
            var actions = UiKit.Div("fr-map-card-actions");
            actions.Add(UiKit.Text(here ? UiText.Get("map.here") : UiText.Get("map.tier", planet.Tier), "fr-tiny", UiKit.Cyan));
            var pin = new Toggle(UiText.Get("map.pin")) { value = gs.IsMapPinned(planet.Id) };
            pin.RegisterValueChangedCallback(e =>
            {
                if (e.newValue == gs.IsMapPinned(planet.Id)) return;
                gs.ToggleMapPin(planet);
                mapWorld.MarkDirtyRepaint();
            });
            pin.name = "map-pin-toggle";
            pin.SetEnabled(!gs.SaveIsReadOnly);
            actions.Add(pin);
            header.Add(actions);
            mapCard.Add(header);
            header.style.flexShrink = 0;
            var scroll = UiKit.VerticalScroll("fr-map-details");
            scroll.style.minHeight = 0; scroll.style.flexShrink = 1;
            mapCard.Add(scroll);
            Button travelAction = null;

            if (!here)
            {
                var row = UiKit.Div("fr-row");
                var status = UiKit.Text(RouteStatus(mapPreview), "fr-small", mapPreview != null && !mapPreview.reachable ? UiKit.Amber : UiKit.Cyan);
                status.style.whiteSpace = WhiteSpace.Normal;
                status.style.flexShrink = 1;
                row.Add(status);
                scroll.Add(row);
                string recoveryKey = null;
                string recoveryIcon = null;
                Color recoveryAccent = UiKit.Amber;
                System.Action recoveryAction = null;
                if (mapPreview != null && !mapPreview.reachable)
                {
                    if (mapPreview.Has(RouteReasons.NoJumpDrive) ||
                        mapPreview.Has(RouteReasons.OutOfRange) ||
                        mapPreview.Has(RouteReasons.Hazard))
                    {
                        recoveryKey = "map.action.ship-systems";
                        recoveryIcon = "ship";
                        recoveryAccent = UiKit.Cyan;
                        recoveryAction = () => OpenShip(ShipPage.Systems);
                    }
                    else if (mapPreview.Has(RouteReasons.NotEnoughFuel))
                    {
                        recoveryKey = "map.action.find-fuel";
                        recoveryIcon = "fuel";
                        recoveryAction = () => OpenResourceSource(gs.db.fuel);
                    }
                }
                if (recoveryAction != null)
                {
                    var recovery = IconBtn(UiText.Get(recoveryKey), recoveryIcon, recoveryAccent, recoveryAction);
                    recovery.name = "map-route-recovery-action";
                    recovery.style.flexShrink = 0;
                    scroll.Add(recovery);
                }
                if (!string.IsNullOrEmpty(mapNextStopPlanetId))
                {
                    var nextStop = gs.universe.Get(mapNextStopPlanetId);
                    if (nextStop != null && Surveyed(nextStop.Star))
                    {
                        scroll.Add(UiKit.Text(UiText.Get("map.next-stop"), "fr-tiny", UiKit.Amber));
                        var nextStopButton = UiKit.Btn(nextStop.Name, UiKit.Cyan, () =>
                        {
                            SelectMapWorld(nextStop);
                            CenterOn(nextStop);
                        });
                        nextStopButton.name = "map-next-stop";
                        nextStopButton.tooltip = UiText.Get("map.next-stop.tooltip", nextStop.Name, planet.Name);
                        scroll.Add(nextStopButton);
                    }
                }
                bool can = mapPreview != null && mapPreview.reachable;
                if (mapPreview == null || !mapPreview.instant)
                {
                    var mode = new Toggle(UiText.Get("map.autopilot.help")) { value = mapAutopilot };
                    mode.RegisterValueChangedCallback(e => { mapAutopilot = e.newValue; InvalidateMapPreview(); BuildMapCard(); });
                    scroll.Add(mode);
                    string price = mapPreview == null ? UiText.Get("map.calculating")
                        : UiText.Get(mapAutopilot ? "map.price.autopilot" : "map.price.manual",
                            (long)mapPreview.totalFuel * GameState.GallonsPerEnergy, gs.FuelGallons, mapPreview.totalSeconds);
                    var priceLabel = UiKit.Text(price, "fr-tiny", UiKit.Muted);
                    priceLabel.style.whiteSpace = WhiteSpace.Normal;
                    scroll.Add(priceLabel);
                }
                var cargoNote = UiKit.Text(UiText.Get("map.departure.cargo-note"), "fr-tiny", UiKit.Muted);
                cargoNote.name = "map-departure-cargo-note";
                cargoNote.style.whiteSpace = WhiteSpace.Normal;
                scroll.Add(cargoNote);
                string action = mapPreview == null ? UiText.Get("map.action.calculating")
                    : can && mapPreview.instant ? UiText.Get(gs.HasPlanetLink(gs.planet, planet) ? "network.travel" : "network.lightspeed")
                    : can ? UiText.Get(mapAutopilot ? "map.action.autopilot" : "map.action.pilot", (long)mapPreview.totalFuel * GameState.GallonsPerEnergy)
                    : UiText.Get("map.action.unavailable");
                var fly = IconBtn(action, "warp", can ? UiKit.Magenta : UiKit.Muted, () => StartTravel(planet, mapAutopilot), false, can);
                UiKit.SetEnabledLook(fly, can);
                fly.tooltip = UiText.Get("map.travel.tooltip", planet.Name);
                fly.name = "map-travel-action";
                fly.style.flexShrink = 0;
                fly.style.marginTop = UiKit.Space.S12;
                travelAction = fly;
            }
            if (planet.Id != gs.planet.Id && gs.NetworkRules != null &&
                gs.StructureOfKind(gs.planet, StructureKind.WarpGate) != null)
            {
                if (gs.HasPlanetLink(gs.planet, planet))
                    scroll.Add(UiKit.Text(UiText.Get("network.link.active"), "fr-small", UiKit.Lime));
                else
                {
                    string reason = gs.PlanetLinkLockReason(planet);
                    var project = Project("link", planet.Id);
                    scroll.Add(ProjectCosts(gs.NetworkCosts(false), project));
                    AddProjectAction(scroll, project);
                    var link = IconBtn(UiText.Get("network.link", planet.Name), "warp", UiKit.Cyan, () =>
                    {
                        bool ok = gs.TryLinkPlanet(planet, out string message);
                        Toast(message, ok ? UiKit.Lime : UiKit.Amber);
                    });
                    link.name = "map-link-world";
                    UiKit.SetEnabledLook(link, reason == null);
                    scroll.Add(link);
                    if (reason != null) scroll.Add(Note(reason, UiKit.Amber));
                }
            }
            scroll.Add(UiKit.Text(UiText.Get(gs.HasBase(planet) ? "map.world.summary-base" : "map.world.summary",
                planet.BuildingSlots, planet.Danger), "fr-small"));
            if (planet.Hazards != Hazards.None)
            {
                scroll.Add(UiKit.Text(UiText.Get("map.hazards.required", PlanetData.HazardText(planet.Hazards), gs.Rules.RequiredPlatingLevel(planet.Tier)), "fr-tiny", UiKit.Amber));
                var gaps = gs.Rules.LandingGaps(gs.Ship, planet.Hazards, planet.Tier);
                if (gaps.Length > 0)
                {
                    foreach (var gap in gaps)
                        scroll.Add(UiKit.Text(UiText.Get("map.hazards.gap", gap.hazard, gap.have, gap.need), "fr-tiny", UiKit.Amber));
                    if (!gs.Ship.enforceHazardPlating)
                        scroll.Add(UiKit.Text(UiText.Get("map.hazards.disabled"), "fr-tiny", UiKit.Muted));
                }
            }
            scroll.Add(SectionLabel(UiText.Get(surveyed ? "map.resources" : "map.unsurveyed")));
            if (!surveyed) scroll.Add(UiKit.Text(UiText.Get("map.survey.help", gs.ScannerRangeLy), "fr-small", UiKit.Muted));
            else
                foreach (var deposit in planet.Descriptor.Deposits)
                {
                    var resource = gs.db.FindResource(deposit.ResourceId);
                    if (resource == null) continue;
                    var row = UiKit.Div("fr-row-wrap");
                    var chip = ResourceIconChip(resource, resource.LocalizedName);
                    if (mapResource == ProjectMapFilter && mapProjectResources.Contains(resource.id))
                    {
                        chip.AddToClassList("fr-project-resource");
                        chip.name = "map-project-resource-" + resource.id;
                        chip.tooltip = UiText.Get("map.project-material");
                    }
                    row.Add(chip);
                    row.Add(UiKit.Text(UiText.Get("map.deposit", deposit.Method, deposit.Richness, deposit.BaseYield), "fr-tiny", UiKit.Muted));
                    scroll.Add(row);
                }
            scroll.Add(SectionLabel(UiText.Get("map.worlds-in", planet.Star.Name.ToUpper())));
            var worlds = UiKit.Div("fr-row-wrap");
            foreach (var world in gs.universe.PlanetsOf(planet.Star))
            {
                var captured = world;
                var button = UiKit.Btn(world.Name, world.Id == planet.Id ? UiKit.Cyan : UiKit.Muted, () => SelectMapWorld(captured));
                button.style.marginRight = 8; button.style.marginBottom = 8;
                worlds.Add(button);
            }
            scroll.Add(worlds);
            if (mapPinPlanets.Count > 0)
            {
                scroll.Add(SectionLabel(UiText.Get("map.pins")));
                foreach (var pinned in mapPinPlanets)
                {
                    var captured = pinned;
                    var button = UiKit.Btn(UiText.Get("map.pinned-world", captured.Name, captured.Star.Name),
                        captured.Id == planet.Id ? UiKit.Cyan : UiKit.Muted,
                        () =>
                        {
                            SelectMapWorld(captured);
                            CenterOn(captured);
                        });
                    button.name = "map-pin-" + captured.Id;
                    button.style.marginBottom = 8;
                    scroll.Add(button);
                }
            }
            var gate = gs.StructureOfKind(gs.planet, StructureKind.WarpGate);
            bool networkReady = gs.NetworkRules != null && gs.IsOperational(gate);
            var network = IconBtn(UiText.Get("network.title"), "warp", networkReady ? UiKit.Cyan : UiKit.Muted, OpenNetwork);
            network.name = "map-open-network";
            network.tooltip = UiText.Get(networkReady ? "network.title" : "network.map.lock");
            UiKit.SetEnabledLook(network, networkReady);
            scroll.Add(network);
            if (travelAction != null) mapCard.Add(travelAction);
            scroll.scrollOffset = new Vector2(0, oldScroll);
            mapCard.RegisterCallback<GeometryChangedEvent>(e => LayoutMapChrome());
            mapView.Add(mapCard);
            LayoutMapChrome();
            LayoutMapChrome();
        }
    }
}
