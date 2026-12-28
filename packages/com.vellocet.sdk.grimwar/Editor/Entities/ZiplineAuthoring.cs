// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Vellocet.Sdk.Entities;

namespace Vellocet.Sdk.Grimwar
{
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    [InitializeOnLoad]
    internal static class ZiplineAuthoring
    {
        private static bool _placing;
        private static Vector3? _start;

        static ZiplineAuthoring()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            EditorApplication.playModeStateChanged += _ => Cancel();
            EditorSceneManager.activeSceneChangedInEditMode += (_, _) => Cancel();
        }

        [MenuItem("GameObject/Vellocet/Movement/Zipline", false, 10)]
        private static void Begin()
        {
            var view = SceneView.lastActiveSceneView ?? EditorWindow.GetWindow<SceneView>();
            _start = null;
            _placing = true;
            view.Focus();
            view.Repaint();
        }

        [MenuItem("GameObject/Vellocet/Movement/Zipline", true)]
        private static bool CanBegin() => !EditorApplication.isPlayingOrWillChangePlaymode;

        private static void Cancel()
        {
            _placing = false;
            _start = null;
            SceneView.RepaintAll();
        }

        private static void OnSceneGUI(SceneView view)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            using var scope = new Handles.DrawingScope(Color.yellow);
            if (_placing)
            {
                Place(view);
                return;
            }

            if (Selection.count != 1 || !Selection.activeGameObject ||
                !Selection.activeGameObject.TryGetComponent<ZiplineMarker>(out var marker) ||
                EditorUtility.IsPersistent(marker)) return;

            var start = marker.transform.position;
            var end = marker.EndPoint;
            Handles.DrawAAPolyLine(3f, start, end);
            DrawDirections(start, end);
            var a = Anchor(start, "A");
            var b = Anchor(end, "B");
            if ((a == start && b == end) || Vector3.Distance(a, b) < 0.5f) return;

            Undo.RecordObjects(new Object[] { marker.transform, marker }, "Move zipline anchor");
            marker.transform.position = a;
            marker.EndPoint = b;
            PrefabUtility.RecordPrefabInstancePropertyModifications(marker.transform);
            PrefabUtility.RecordPrefabInstancePropertyModifications(marker);
        }

        private static Vector3 Anchor(Vector3 position, string label)
        {
            var size = HandleUtility.GetHandleSize(position) * 0.115f;
            Handles.Label(position + Vector3.up * (size * 1.5f), label);
            EditorGUI.BeginChangeCheck();
            var next = Handles.FreeMoveHandle(position, size, Vector3.zero, AnchorCap);
            if (!EditorGUI.EndChangeCheck()) return position;
            return Pick(next);
        }

        private static void AnchorCap(int id, Vector3 position, Quaternion rotation, float size, EventType type)
        {
            // A shares the transform pivot. Give only the ball priority over the Move tool's axis handles.
            if (type == EventType.Layout && HandleUtility.DistanceToCircle(position, size * 0.5f) == 0f)
                HandleUtility.AddControl(id, -1f);
            else
                Handles.SphereHandleCap(id, position, rotation, size, type);
        }

        private static Vector3 Pick(Vector3 fallback)
        {
            var e = Event.current;
            // Shift keeps a free drag at its current depth when a wall is behind the anchor.
            var normal = Vector3.up;
            var surface = fallback;
            var hit = !e.shift && HandleUtility.PlaceObject(e.mousePosition, out surface, out normal);
            var point = hit ? surface : fallback;
            if (!EditorSnapSettings.gridSnapEnabled && !EditorGUI.actionKey) return point;
            var origin = EditorSnapSettings.gridPosition;
            var rotation = EditorSnapSettings.gridRotation;
            var step = EditorSnapSettings.gridSnapEnabled ? EditorSnapSettings.gridSize : EditorSnapSettings.move;
            var local = Quaternion.Inverse(rotation) * (point - origin);
            var snapped = origin + rotation * Snapping.Snap(local, step);
            return hit ? new Plane(normal, point).ClosestPointOnPlane(snapped) : snapped;
        }

        private static void Place(SceneView view)
        {
            var e = Event.current;
            if ((e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) ||
                (e.type == EventType.MouseDown && e.button == 1))
            {
                Cancel();
                e.Use();
                return;
            }
            if (e.alt) return;
            if (e.type == EventType.Layout)
                HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            if (e.type == EventType.MouseMove) view.Repaint();
            if (e.type != EventType.Repaint && e.type != EventType.MouseDown) return;

            var ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            var plane = new Plane(view.camera.transform.forward, _start ?? view.pivot);
            if (!plane.Raycast(ray, out var distance)) return;
            var point = Pick(ray.GetPoint(distance));
            var valid = !_start.HasValue || Vector3.Distance(_start.Value, point) >= 0.5f;
            if (e.type == EventType.Repaint)
            {
                if (!valid) Handles.color = Color.red;
                if (_start is { } a)
                {
                    Handles.DrawAAPolyLine(3f, a, point);
                    if (valid) DrawDirections(a, point);
                    DrawPoint(a);
                }
                DrawPoint(point);
                Handles.Label(point, !valid ? "  Minimum length 0.5 m" :
                    _start.HasValue ? "  Place zipline end (Esc to cancel)" : "  Place zipline start (Esc to cancel)");
                return;
            }
            if (e.button != 0 || GUIUtility.hotControl != 0) return;
            e.Use();
            if (!valid) return;
            if (_start is not { } start)
            {
                _start = point;
                view.Repaint();
                return;
            }

            Cancel();
            var go = new GameObject("func_zipline");
            StageUtility.PlaceGameObjectInCurrentStage(go);
            GameObjectUtility.EnsureUniqueNameForSibling(go);
            go.transform.position = start;
            go.AddComponent<ZiplineMarker>().EndPoint = point;
            Undo.RegisterCreatedObjectUndo(go, "Create zipline");
            Selection.activeGameObject = go;
        }

        [DrawGizmo(GizmoType.NonSelected)]
        private static void DrawDirections(ZiplineMarker marker, GizmoType _)
        {
            using var scope = new Handles.DrawingScope(Color.yellow);
            DrawDirections(marker.transform.position, marker.EndPoint);
        }

        private static void DrawDirections(Vector3 a, Vector3 b)
        {
            if (!Camera.current) return;
            var span = b - a;
            var direction = span.normalized;
            var side = Vector3.Cross(Camera.current.transform.forward, direction).normalized;
            if (side == Vector3.zero) return;
            if (ZiplineMarker.IsBidirectional(span))
            {
                Arrow(a + span * .35f, -direction);
                Arrow(a + span * .65f, direction);
            }
            else Arrow((a + b) * .5f, span.y > 0 ? -direction : direction);

            void Arrow(Vector3 tip, Vector3 forward)
            {
                var size = Mathf.Min(span.magnitude * .12f, HandleUtility.GetHandleSize(tip) * .16f);
                var tail = tip - forward * size;
                var wing = side * (size * .6f);
                Handles.DrawAAPolyLine(3f, tail + wing, tip, tail - wing);
            }
        }

        private static void DrawPoint(Vector3 point) => Handles.SphereHandleCap(0, point, Quaternion.identity,
            HandleUtility.GetHandleSize(point) * 0.115f, EventType.Repaint);
    }
}
