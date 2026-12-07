using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
 internal static class AroundTheWorld80Intro
 {
 private static bool ShouldReplay
 {
 get
 {
 if (!AroundTheWorld80.Active) return false;
 return AroundTheWorld80.SkipIntro();
 }
 }

 [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleClientFromIntro))]
 internal static class IntroReplayPatch
 {
 private static void Postfix(StoreClientManager __instance)
 {
 try
 {
 if (!ShouldReplay) return;
 if (__instance == null) return;
 var station = StoreStation.Instance;
 if (station == null) return;
 if (station.dayCounter != AroundTheWorld80.StartDay + 1) return;
 var store = PlayerStore.Instance;
 var data = store == null ? null : store.storeClientData;
 bool sawyerGone = false;
 if (data != null) sawyerGone = data.isSawyerDead;
 if (StartingPerk.IsSawyerCrew()) sawyerGone = true;
 if (!sawyerGone)
 {
 __instance.AddClient(StoreClientListStory.CreateJanitorIntroduction());
 }
 __instance.AddClient(StoreClientListWanted.CreateWanted4());
 __instance.AddClient(StoreClientListTier.CreateMaintenanceWorker());
 __instance.AddClient(StoreClientList.CreateScavGeneral());
 DiagSwitch.Log(Plugin.LogTag + "80day day81: replay day-10 fixed visits");
 }
 catch (Exception e) { Debug.LogWarning(Plugin.LogTag + "80day day81 replay failed " + e.Message); }
 }
 }
 }
}
