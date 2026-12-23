// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using UnityEngine;
using Vellocet.Sdk.Entities.Base;
using Vellocet.Sdk.Entities.Signals;

namespace Vellocet.Sdk.Entities
{
    [EntityClass("func_zipline")]
    [EntityAuthoring("Movement", EntityPlacementKind.Point, "Zipline")]
    public sealed class ZiplineMarker : EntityMarker<ZiplineMarker.Input, ZiplineMarker.Output>
    {
        public enum Input { }
        public enum Output { }
        public override EntitySignalCapabilities SignalCapabilities => EntitySignalCapabilities.None;

        [SerializeField, Tooltip("Drag either anchor in the viewport. Cables up to 15 degrees allow travel in both directions. Steeper cables run downhill. This offset is in local metres.")]
        private Vector3 endOffset = new(0f, -5f, 20f);

        [field: SerializeField, Min(0.1f)]
        public float MountRadius { get; private set; } = 0.85f;

        [field: SerializeField, Min(0f)]
        public float Acceleration { get; private set; } = 18f;

        [field: SerializeField, Min(1f)]
        public float MaxSpeed { get; private set; } = 26f;

        // Allow for roundoff when a transform rotates a span to exactly 15 degrees.
        private static readonly float TwoWayGrade = Mathf.Sin(15f * Mathf.Deg2Rad) + 1e-7f;

        public static bool IsBidirectional(Vector3 span) =>
            Mathf.Abs(span.y) <= span.magnitude * TwoWayGrade;

        public Vector3 EndPoint
        {
            get => transform.TransformPoint(endOffset);
#if UNITY_EDITOR
            set => endOffset = transform.InverseTransformPoint(value);
#endif
        }

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            var start = transform.position;
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(start, EndPoint);
            Gizmos.DrawWireSphere(start, 0.1f);
            Gizmos.DrawWireSphere(EndPoint, 0.1f);
        }
#endif
    }
}
