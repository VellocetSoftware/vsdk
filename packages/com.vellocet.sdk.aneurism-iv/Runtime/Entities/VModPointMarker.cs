using System;
using UnityEngine;
using Vellocet.Sdk.Entities.Base;
using Vellocet.Sdk.Entities.Signals;

namespace Vellocet.Sdk.Aneurism.Entities
{
    [EntityClass("info_vmod_point")]
    [EntityAuthoring("Map setup", EntityPlacementKind.Point, "VMod Point")]
    public sealed class VModPointMarker : EntityMarker
    {
        [SerializeField, Tooltip("Identifier understood by the mod. Multiple points can use the same ID.")]
        private string pointId = "spawn";
        [SerializeField, Tooltip("Optional text interpreted by the mod, for example a pickup item ID.")]
        private string data = "";

        public string PointId => pointId;
        public string Data => data;
        public override string[] Inputs => Array.Empty<string>();
        public override string[] Outputs => Array.Empty<string>();
        public override EntitySignalCapabilities SignalCapabilities => EntitySignalCapabilities.None;
    }
}
