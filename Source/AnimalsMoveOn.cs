using HarmonyLib;
using RimWorld;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace TKS_AnimalsMoveOn
{
    [StaticConstructorOnStartup]
    public static class InsertHarmony
    {
        static InsertHarmony()
        {
            Harmony harmony = new Harmony("TKS_AnimalsMoveOn");
            harmony.PatchAll();
            Log.Message("TKS_AnimalsMoveOn: Patching finished");
        }
    }

    public class TKS_AnimalsMoveOn : Mod
    {
        public static TKS_AnimalsMoveOnSettings settings;

        public TKS_AnimalsMoveOn(ModContentPack content) : base(content)
        {
            settings = GetSettings<TKS_AnimalsMoveOnSettings>();
        }

        public override string SettingsCategory()
        {
            return "Animals Move On";
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Listing_Standard listingStandard = new Listing_Standard();
            listingStandard.Begin(inRect);
            listingStandard.Label("TKSAnimalsMoveOnRadius".Translate(settings.herdRadius), tooltip: "TKSAnimalsMoveOnRadiusToolTip".Translate());
            settings.herdRadius = (int)listingStandard.Slider(settings.herdRadius, 4f, 30f);
            listingStandard.CheckboxLabeled("TKSAnimalsMoveOnOnlyWhenFull".Translate(), ref settings.onlyWhenEcosystemFull, "TKSAnimalsMoveOnOnlyWhenFullToolTip".Translate());
            listingStandard.CheckboxLabeled("TKSAnimalsMoveOnShowMessage".Translate(), ref settings.showMessage, "TKSAnimalsMoveOnShowMessageToolTip".Translate());
            listingStandard.End();
            base.DoSettingsWindowContents(inRect);
        }
    }

    public class TKS_AnimalsMoveOnSettings : ModSettings
    {
        //animals of the same kind within this many cells of each other count as one herd (chained, so a strung-out herd is still found)
        public int herdRadius = 12;

        //only make the herd follow when the map has as many wild animals as the biome allows; otherwise the leaver goes alone, as in vanilla
        public bool onlyWhenEcosystemFull = false;

        //show a message when a herd moves on
        public bool showMessage = true;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref herdRadius, "herdRadius", 12);
            Scribe_Values.Look(ref onlyWhenEcosystemFull, "onlyWhenEcosystemFull", false);
            Scribe_Values.Look(ref showMessage, "showMessage", true);
            base.ExposeData();
        }
    }

    public static class MoveOnUtility
    {
        //a wild animal that can lead or join a herd leaving the map
        public static bool IsFreeWildAnimal(Pawn pawn)
        {
            return pawn.Spawned
                && pawn.Faction == null
                && pawn.RaceProps.Animal
                && !pawn.Downed
                && !pawn.InMentalState
                && pawn.GetLord() == null;
        }

        //every free wild animal of the leader's kind within herdRadius of the leader or of another herd member
        public static List<Pawn> FindHerd(Pawn leader)
        {
            List<Pawn> candidates = new List<Pawn>();
            IReadOnlyList<Pawn> allPawns = leader.Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < allPawns.Count; i++)
            {
                Pawn other = allPawns[i];
                if (other != leader && other.def == leader.def && IsFreeWildAnimal(other))
                {
                    candidates.Add(other);
                }
            }

            List<Pawn> herd = new List<Pawn>();
            if (candidates.Count == 0)
            {
                return herd;
            }

            float radiusSquared = TKS_AnimalsMoveOn.settings.herdRadius * TKS_AnimalsMoveOn.settings.herdRadius;
            Queue<Pawn> toVisit = new Queue<Pawn>();
            toVisit.Enqueue(leader);
            while (toVisit.Count > 0)
            {
                Pawn current = toVisit.Dequeue();
                for (int i = candidates.Count - 1; i >= 0; i--)
                {
                    if ((candidates[i].Position - current.Position).LengthHorizontalSquared <= radiusSquared)
                    {
                        herd.Add(candidates[i]);
                        toVisit.Enqueue(candidates[i]);
                        candidates.RemoveAt(i);
                    }
                }
            }
            return herd;
        }

        //send the leader and its herd off the map near exitCell, the same way vanilla herd migrations leave
        public static void MoveOn(Pawn leader, IntVec3 exitCell)
        {
            List<Pawn> herd = FindHerd(leader);

            //herd members that can't walk to the exit stay behind, rather than sitting in a lord forever
            herd.RemoveAll(member => !member.CanReach(exitCell, PathEndMode.OnCell, Danger.Deadly));

            List<Pawn> group = new List<Pawn>(herd);
            group.Add(leader);
            LordMaker.MakeNewLord(null, new LordJob_ExitMapNear(exitCell, LocomotionUrgency.Walk), leader.Map, group);

            //wake the herd up and get it moving now; the leader's own job is handled by the caller
            foreach (Pawn member in herd)
            {
                member.jobs.EndCurrentJob(JobCondition.InterruptForced);
            }

            if (TKS_AnimalsMoveOn.settings.showMessage && herd.Count > 0)
            {
                Messages.Message("TKSAnimalsMoveOnMessage".Translate(leader.kindDef.GetLabelPlural()).CapitalizeFirst(), new LookTargets(group), MessageTypeDefOf.NeutralEvent);
            }
        }
    }

    //vanilla wild animals leave on their own (randomly, wrong season, starving, timed out); make the rest of the herd go too
    [HarmonyPatch(typeof(JobGiver_ExitMap), "TryGiveJob")]
    public static class JobGiver_ExitMap_TryGiveJob
    {
        public static void Postfix(JobGiver_ExitMap __instance, Pawn pawn, Job __result)
        {
            //only walking exits: flying animals fly off alone, and dig jobs are a step on the way rather than the exit itself
            if (__result == null || !__result.exitMapOnArrival || !(__instance is JobGiver_ExitMapRandom))
            {
                return;
            }
            if (!MoveOnUtility.IsFreeWildAnimal(pawn))
            {
                return;
            }
            if (TKS_AnimalsMoveOn.settings.onlyWhenEcosystemFull && !pawn.Map.wildAnimalSpawner.AnimalEcosystemFull)
            {
                return;
            }
            MoveOnUtility.MoveOn(pawn, __result.targetA.Cell);
        }
    }

    //dev mode button on wild animals to send them and their herd off the map now
    [HarmonyPatch(typeof(Pawn), "GetGizmos")]
    public static class Pawn_GetGizmos
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> gizmos, Pawn __instance)
        {
            foreach (Gizmo gizmo in gizmos)
            {
                yield return gizmo;
            }

            if (!Prefs.DevMode || !MoveOnUtility.IsFreeWildAnimal(__instance))
            {
                yield break;
            }

            yield return new Command_Action
            {
                defaultLabel = "DEV: Move on",
                defaultDesc = "Send this animal and its herd off the map.",
                action = delegate
                {
                    if (!RCellFinder.TryFindRandomExitSpot(__instance, out IntVec3 exitCell))
                    {
                        Messages.Message("No reachable map edge for " + __instance.LabelShort, MessageTypeDefOf.RejectInput, historical: false);
                        return;
                    }
                    MoveOnUtility.MoveOn(__instance, exitCell);
                    __instance.jobs.EndCurrentJob(JobCondition.InterruptForced);
                }
            };
        }
    }
}
