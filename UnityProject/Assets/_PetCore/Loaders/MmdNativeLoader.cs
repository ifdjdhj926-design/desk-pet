using System;
using System.Threading;
using System.Threading.Tasks;

namespace DeskPet.Loaders
{
    /// <summary>
    /// Phase 4 native MMD (.pmx/.vmd + Bullet physics via saba C ABI) loader stub.
    /// </summary>
    public sealed class MmdNativeLoader : ICharacterLoader
    {
        public string LoaderType => "mmd";

        public bool CanLoad(CharacterLoadRequest req)
        {
            if (req.ManifestOverride != null && req.ManifestOverride.loader == "mmd") return true;
            return !string.IsNullOrEmpty(req.DirectFilePath) &&
                   req.DirectFilePath.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase);
        }

        public Task<PetCharacterInstance> LoadAsync(CharacterLoadRequest req, CancellationToken ct)
        {
            throw new NotImplementedException("MmdNativeLoader is scheduled for Phase 4 (T4.1/T4.2).");
        }
    }
}
