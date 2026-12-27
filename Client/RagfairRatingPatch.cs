using System;
using System.Reflection;
using EFT;
using EFT.HandBook;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Ragfair;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;

namespace QuickCashExchangeClient;

public static class RagfairRatingPatch
{
    internal sealed class RagfairScreenShowPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(
                typeof(RagfairScreen),
                nameof(RagfairScreen.Show),
                new[]
                {
                    typeof(Profile),
                    typeof(InventoryController),
                    typeof(Il2CppReferenceArray<CompoundItem>),
                    typeof(IHealthController),
                    typeof(IEftSession),
                    typeof(RagfairSearch)
                })
                ?? throw new MissingMethodException(typeof(RagfairScreen).FullName, nameof(RagfairScreen.Show));
        }

        [PatchPostfix]
        public static void Postfix(RagfairScreen __instance, Profile profile, IEftSession session)
        {
            try
            {
                if (profile?.RagfairInfo != null && session?.RagFair != null)
                {
                    if (session.RagFair.MyRating < profile.RagfairInfo.Rating)
                    {
                        session.RagFair.IsRatingGrowing = profile.RagfairInfo.IsRatingGrowing;
                        session.RagFair.MyRating = profile.RagfairInfo.Rating;
                    }
                    __instance.UpdateRagfairRating(session.RagFair.MyRating, session.RagFair.IsRatingGrowing);
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogWarning($"[QuickCash] RagfairScreenShowPatch 异常: {ex.Message}");
            }
        }
    }

    internal sealed class AddOfferWindowShowPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(
                typeof(AddOfferWindow),
                nameof(AddOfferWindow.Show),
                new[]
                {
                    typeof(InventoryController),
                    typeof(Il2CppReferenceArray<CompoundItem>),
                    typeof(RagFair),
                    typeof(Handbook),
                    typeof(ItemUiContext),
                    typeof(WeaponPreviewPool),
                    typeof(Item)
                })
                ?? throw new MissingMethodException(typeof(AddOfferWindow).FullName, nameof(AddOfferWindow.Show));
        }

        [PatchPostfix]
        public static void Postfix(AddOfferWindow __instance, RagFair ragfair)
        {
            try
            {
                var profile = ItemUiContext.Instance?.Session?.Profile;
                if (profile?.RagfairInfo != null && ragfair != null)
                {
                    if (ragfair.MyRating < profile.RagfairInfo.Rating)
                    {
                        ragfair.IsRatingGrowing = profile.RagfairInfo.IsRatingGrowing;
                        ragfair.MyRating = profile.RagfairInfo.Rating;
                    }
                    __instance.UpdateRagfairRating(ragfair.MyRating, ragfair.IsRatingGrowing);
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogWarning($"[QuickCash] AddOfferWindowShowPatch 异常: {ex.Message}");
            }
        }
    }
}
