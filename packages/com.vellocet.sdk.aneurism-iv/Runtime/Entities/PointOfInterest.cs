using System;
using UnityEngine;

namespace UI.HUD
{
    [CreateAssetMenu(fileName = "New Point Of Interest", menuName = "AneurismIV/Point Of Interest")]
    public class PointOfInterest : ScriptableObject
    {
        public new string name;
        public Color color;
        public Sprite icon;
        [Tooltip("Entity classes or archetype IDs tasks can point at. Leave empty to use map waypoints with this name.")]
        public string[] entities = Array.Empty<string>();
        [Tooltip("Point at broken machines instead of working ones.")]
        public bool broken;
    }
}