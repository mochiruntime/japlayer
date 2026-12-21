using System.Runtime.InteropServices;
using System.Text;
using Japlayer.OpenXr.Models;
using Silk.NET.OpenXR;
using XrAction = Silk.NET.OpenXR.Action;

namespace Japlayer.OpenXr
{
    internal sealed unsafe class OpenXrInputMapper(XR xr, Instance instance, Session session) : IDisposable
    {
        private readonly XR _xr = xr;
        private readonly Instance _instance = instance;
        private readonly Session _session = session;
        private ActionSet _actionSet;
        private XrAction _playPauseAction;
        private XrAction _saveHighlightAction;
        private XrAction _nextHighlightAction;
        private XrAction _previousHighlightAction;
        private XrAction _recenterAction;
        private XrAction _exitAction;
        private XrAction _seekAxisAction;
        private XrAction _zoomAxisAction;
        private OpenXrProjectionMath.ThumbstickSeekState _seekState = OpenXrProjectionMath.ThumbstickSeekState.Initial;
        private double _lastPollTimeSeconds;
        private bool _isAttached;
        private bool _isDisposed;

        public void Initialize()
        {
            var actionSetInfo = new ActionSetCreateInfo(StructureType.ActionSetCreateInfo)
            {
                Priority = 0
            };
            CopyAscii("japlayer_playback", actionSetInfo.ActionSetName, 64);
            CopyAscii("Japlayer VR Playback", actionSetInfo.LocalizedActionSetName, 128);
            CheckResult(_xr.CreateActionSet(_instance, &actionSetInfo, ref _actionSet), "CreateActionSet");

            _playPauseAction = CreateAction(ActionType.BooleanInput, "play_pause", "Play / Pause");
            _saveHighlightAction = CreateAction(ActionType.BooleanInput, "save_highlight", "Save Highlight");
            _nextHighlightAction = CreateAction(ActionType.BooleanInput, "next_highlight", "Next Highlight");
            _previousHighlightAction = CreateAction(ActionType.BooleanInput, "previous_highlight", "Previous Highlight");
            _recenterAction = CreateAction(ActionType.BooleanInput, "recenter", "Recenter View");
            _exitAction = CreateAction(ActionType.BooleanInput, "exit_vr", "Exit VR Headset");
            _seekAxisAction = CreateAction(ActionType.FloatInput, "seek_axis", "Seek");
            _zoomAxisAction = CreateAction(ActionType.FloatInput, "zoom_axis", "Zoom");

            // Hardware-agnostic fallback profile
            TrySuggestBindings(
                "/interaction_profiles/khr/simple_controller",
                [
                    (_playPauseAction, "/user/hand/right/input/select/click"),
                    (_exitAction, "/user/hand/left/input/menu/click")
                ]);

            // Meta Quest 3 / Touch Plus profile
            TrySuggestBindings(
                "/interaction_profiles/oculus/touch_controller",
                [
                    (_playPauseAction, "/user/hand/right/input/a/click"),
                    (_playPauseAction, "/user/hand/left/input/x/click"),
                    (_saveHighlightAction, "/user/hand/left/input/y/click"),
                    (_nextHighlightAction, "/user/hand/right/input/trigger/value"),
                    (_nextHighlightAction, "/user/hand/left/input/trigger/value"),
                    (_previousHighlightAction, "/user/hand/right/input/squeeze/value"),
                    (_previousHighlightAction, "/user/hand/left/input/squeeze/value"),
                    (_recenterAction, "/user/hand/right/input/thumbstick/click"),
                    (_recenterAction, "/user/hand/left/input/thumbstick/click"),
                    (_exitAction, "/user/hand/left/input/menu/click"),
                    (_seekAxisAction, "/user/hand/right/input/thumbstick/x"),
                    (_seekAxisAction, "/user/hand/left/input/thumbstick/x"),
                    (_zoomAxisAction, "/user/hand/right/input/thumbstick/y"),
                    (_zoomAxisAction, "/user/hand/left/input/thumbstick/y")
                ]);

            var actionSet = _actionSet;
            var attachInfo = new SessionActionSetsAttachInfo(StructureType.SessionActionSetsAttachInfo)
            {
                CountActionSets = 1,
                ActionSets = &actionSet
            };
            CheckResult(_xr.AttachSessionActionSets(_session, &attachInfo), "AttachSessionActionSets");
            _isAttached = true;
        }

        public void PollCommands(double elapsedSeconds, Action<OpenXrCommand> emitCommand)
        {
            if (!_isAttached || _isDisposed)
            {
                return;
            }

            var activeSet = new ActiveActionSet(_actionSet, 0);
            var syncInfo = new ActionsSyncInfo(StructureType.ActionsSyncInfo)
            {
                CountActiveActionSets = 1,
                ActiveActionSets = &activeSet
            };

            if (_xr.SyncAction(_session, &syncInfo) != Result.Success)
            {
                return;
            }

            if (WasButtonPressed(_playPauseAction))
            {
                emitCommand(OpenXrCommand.PlayPause);
            }

            if (WasButtonPressed(_saveHighlightAction))
            {
                emitCommand(OpenXrCommand.SaveHighlight);
            }

            if (WasButtonPressed(_nextHighlightAction))
            {
                emitCommand(OpenXrCommand.SkipHighlight);
            }

            if (WasButtonPressed(_previousHighlightAction))
            {
                emitCommand(OpenXrCommand.PreviousHighlight);
            }

            if (WasButtonPressed(_recenterAction))
            {
                emitCommand(OpenXrCommand.Recenter);
            }

            if (WasButtonPressed(_exitAction))
            {
                emitCommand(OpenXrCommand.Exit);
            }

            var deltaSeconds = _lastPollTimeSeconds > 0.0
                ? Math.Clamp(elapsedSeconds - _lastPollTimeSeconds, 0.0, 0.1)
                : 0.0;
            _lastPollTimeSeconds = elapsedSeconds;

            var seekX = GetFloatState(_seekAxisAction);
            var seekDelta = OpenXrProjectionMath.EvaluateThumbstickSeek(
                seekX,
                elapsedSeconds,
                ref _seekState);

            if (seekDelta.HasValue)
            {
                emitCommand(OpenXrCommand.Seek(seekDelta.Value));
            }

            var zoomY = GetFloatState(_zoomAxisAction);
            var zoomDelta = OpenXrProjectionMath.EvaluateThumbstickZoom(zoomY, deltaSeconds);
            if (zoomDelta.HasValue)
            {
                emitCommand(OpenXrCommand.Zoom(zoomDelta.Value));
            }
        }

        private XrAction CreateAction(ActionType actionType, string name, string localizedName)
        {
            var createInfo = new ActionCreateInfo(StructureType.ActionCreateInfo)
            {
                ActionType = actionType
            };
            CopyAscii(name, createInfo.ActionName, 64);
            CopyAscii(localizedName, createInfo.LocalizedActionName, 128);
            XrAction action = default;
            CheckResult(_xr.CreateAction(_actionSet, &createInfo, ref action), $"CreateAction({name})");
            return action;
        }

        private void TrySuggestBindings(string interactionProfilePath, (XrAction Action, string Path)[] bindings)
        {
            if (!TryStringToPath(interactionProfilePath, out var profilePath))
            {
                return;
            }

            var suggested = new List<ActionSuggestedBinding>(bindings.Length);
            foreach (var (action, pathString) in bindings)
            {
                if (TryStringToPath(pathString, out var bindingPath))
                {
                    suggested.Add(new ActionSuggestedBinding(action, bindingPath));
                }
            }

            if (suggested.Count == 0)
            {
                return;
            }

            var array = suggested.ToArray();
            fixed (ActionSuggestedBinding* ptr = array)
            {
                var suggestInfo = new InteractionProfileSuggestedBinding(StructureType.InteractionProfileSuggestedBinding)
                {
                    InteractionProfile = profilePath,
                    CountSuggestedBindings = (uint)array.Length,
                    SuggestedBindings = ptr
                };
                _xr.SuggestInteractionProfileBinding(_instance, &suggestInfo);
            }
        }

        private bool TryStringToPath(string pathString, out ulong path)
        {
            path = 0;
            var bytes = Encoding.UTF8.GetBytes(pathString + "\0");
            fixed (byte* ptr = bytes)
            {
                return _xr.StringToPath(_instance, ptr, ref path) == Result.Success;
            }
        }

        private bool WasButtonPressed(XrAction action)
        {
            var getInfo = new ActionStateGetInfo(StructureType.ActionStateGetInfo)
            {
                Action = action
            };
            var state = new ActionStateBoolean(StructureType.ActionStateBoolean);
            return _xr.GetActionStateBoolean(_session, &getInfo, &state) == Result.Success &&
                   state.IsActive != 0 &&
                   state.ChangedSinceLastSync != 0 &&
                   state.CurrentState != 0;
        }

        private float GetFloatState(XrAction action)
        {
            var getInfo = new ActionStateGetInfo(StructureType.ActionStateGetInfo)
            {
                Action = action
            };
            var state = new ActionStateFloat(StructureType.ActionStateFloat);
            return _xr.GetActionStateFloat(_session, &getInfo, &state) == Result.Success &&
                   state.IsActive != 0
                ? state.CurrentState
                : 0f;
        }

        private static void CopyAscii(string value, byte* destination, int capacity)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var count = Math.Min(bytes.Length, capacity - 1);
            Marshal.Copy(bytes, 0, (IntPtr)destination, count);
            destination[count] = 0;
        }

        private static void CheckResult(Result result, string operation)
        {
            if (result != Result.Success)
            {
                throw new InvalidOperationException($"OpenXR {operation} failed with result: {result}");
            }
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            if (_actionSet.Handle != 0)
            {
                _xr.DestroyActionSet(_actionSet);
                _actionSet = default;
            }
        }
    }
}
