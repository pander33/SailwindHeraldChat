namespace SailwindHeraldChat.Core
{
    // Unity-free identity fence, also exercised with two simulated page
    // materials sharing one native texture. No shared material is a valid lease.
    internal static class HeraldPublicPagePolicy
    {
        internal static bool CanBorrowMaterial(object recordedRenderer, object renderer,
            object recordedMaterial, object material, bool foreignTextureOverride)
            => recordedRenderer != null && recordedMaterial != null && !foreignTextureOverride &&
               ReferenceEquals(recordedRenderer, renderer) && ReferenceEquals(recordedMaterial, material);

        internal static bool OwnsObserverTexture(object issuedTexture, object installedTexture)
            => issuedTexture != null && ReferenceEquals(issuedTexture, installedTexture);

        internal static bool MayBake(bool visible) => visible;
    }
}
