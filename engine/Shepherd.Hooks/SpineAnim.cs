// kit 14.4 spine track, row (b) (vita/notes/kit14-4-spine.md): the seam for Spine animations made whole when first asked for. tools/Rewriter
// --spine-lazyanim rewrites the owner's copy of spine-unity.dll (owner-local; the game's own DLL is never touched): the two members through
// which every Animation object leaves a SkeletonData -- FindAnimation(name) and the Animations getter -- call Found / All right before they
// return (the value they return unchanged). With no engine handler (kit 14.4: only the Mac's measurement installs one) both do nothing:
// every animation is built at load exactly as before.
using System;
namespace Shepherd.Hooks
{
    public static class SpineAnim
    {
        /// <summary>The engine's handlers; null = nothing happens. OnFound(animation or null, skeletonData); OnAll(skeletonData).</summary>
        public static Action<object, object> OnFound;
        public static Action<object> OnAll;
        /// <summary>SkeletonData.FindAnimation, right before each return: the animation it answers (null: none of that name).</summary>
        public static void Found(object animation, object skeletonData) { var f = OnFound; if (f != null) f(animation, skeletonData); }
        /// <summary>SkeletonData.Animations' getter, right before its return: the caller gets every animation.</summary>
        public static void All(object skeletonData) { var f = OnAll; if (f != null) f(skeletonData); }
    }
}
