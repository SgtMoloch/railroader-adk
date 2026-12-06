using System;

// ReSharper disable InconsistentNaming

namespace AssetPack.Common
{
    [Serializable]
    public struct Asset
    {
        public string name;
        public string type;
        /// <summary>Relative to the pack folder, with '/' separators; also the asset's name in the bundle.</summary>
        public string path;

        public Asset(string name, string type, string path)
        {
            this.name = name;
            this.type = type;
            this.path = path;
        }
    }
}
