extern alias JetBrainsAnnotations;
using System;
using KSP.Localization;
using UnityEngine;

/*
 * Optimized launches for RSS/RO
 */

namespace MuMech
{
    public class MechJebModuleAscentPVGAutopilot : MechJebModuleAscentBaseAutopilot
    {
        public MechJebModuleAscentPVGAutopilot(MechJebCore core) : base(core)
        {
        }

        private MechJebModuleAscentSettings _ascentSettings => Core.AscentSettings;

        // ---- AscentPlanner 的弹道文件 ----
        private MechJebAscentProfile _profile;
        private string               _profileError;

        // 发动机时间（由剩余燃烧时间反推）
        private const double EngineTimeRefresh = 0.1;
        private double _engineRefreshStamp;
        private double _engineSampleStamp;
        private double _engineRemainingSample;
        private bool   _engineHaveSample;

        // heading 兜底（Core.Guidance.Heading 还没准备好时用）
        private double _fallbackHeading = double.NaN;
        private double _fallbackStamp;

        protected override void OnModuleEnabled()
        {
            base.OnModuleEnabled();
            _mode = AscentMode.VERTICAL_ASCENT;

            _profile      = MechJebAscentProfile.TryLoad(out _profileError);
            _engineHaveSample = false;

            if (_profile != null)
            {
                _mode = AscentMode.TRACK_PROFILE;
                Debug.Log($"[MechJeb2] 已加载弹道文件：{_profile.Pitch.Length} 点 / {_profile.Duration:F1}s / 飞船 {_profile.Craft}");
            }
            else
            {
                Debug.LogWarning("[MechJeb2] 未使用弹道文件，回退到原有上升程序：" + _profileError);
            }

            Core.Guidance.Users.Add(this);
            Core.Guidance.CascadeDisable(this);
            Core.Glueball.Users.Add(this);
        }

        protected override void OnModuleDisabled()
        {
            base.OnModuleDisabled();
            Core.Guidance.Users.Remove(this);
            Core.Glueball.Users.Remove(this);
        }

        public override void Drive(FlightCtrlState s)
        {
            if (TimedLaunch)
            {
                if (TMinus <= AscentSettings.WarpCountDown)
                {
                    SetTarget();
                    Core.Guidance.AssertStart(false);
                }
            }
            else
            {
                SetTarget();
                Core.Guidance.AssertStart();
            }
            base.Drive(s);
        }

        private enum AscentMode
        {
            VERTICAL_ASCENT,
            PITCHPROGRAM,
            ZEROLIFT,
            TRACK_PROFILE,
            GUIDANCE,
            EXIT
        }

        private AscentMode _mode;

        protected override bool DriveAscent2()
        {
            switch (_mode)
            {
                case AscentMode.VERTICAL_ASCENT:
                    DriveVerticalAscent();
                    break;

                case AscentMode.PITCHPROGRAM:
                    DrivePitchProgram();
                    break;

                case AscentMode.ZEROLIFT:
                    DriveZeroLift();
                    break;

                case AscentMode.TRACK_PROFILE:
                    DriveTrackProfile();
                    break;

                case AscentMode.GUIDANCE:
                    DriveGuidance();
                    break;
            }

            // 没有弹道文件时给个提示（只在原有程序里显示，不干扰剖面跟踪）
            if (_profile == null && _mode != AscentMode.TRACK_PROFILE && !string.IsNullOrEmpty(_profileError))
                Status += $"  [未加载弹道文件：{_profileError}]";

            return _mode != AscentMode.EXIT;
        }

        private void SetTarget()
        {
            double peR = MainBody.Radius + AscentSettings.DesiredOrbitAltitude;
            double apR = MainBody.Radius + AscentSettings.DesiredApoapsis;
            if (_ascentSettings.DesiredApoapsis < 0)
                apR = _ascentSettings.DesiredApoapsis;
            double attR = MainBody.Radius +
                          (AscentSettings.OptimizeStage < 0 ? AscentSettings.DesiredAttachAltFixed : AscentSettings.DesiredAttachAlt);

            bool lanflag = _ascentSettings.LaunchingToPlane || _ascentSettings.LaunchingToMatchLan || _ascentSettings.LaunchingToLan;
            double lan = _ascentSettings.LaunchingToPlane || _ascentSettings.LaunchingToMatchLan
                ? Core.Target.TargetOrbit.LAN
                : (double)AscentSettings.DesiredLan;

            double inclination = AscentSettings.DesiredInclination;
            bool attachAltFlag = AscentSettings.OptimizeStage < 0 || AscentSettings.AttachAltFlag;

            // if we are launchingToPlane other code in MJ fixes the sign of the inclination to be correct
            // FIXME: can we just use autopilot.desiredInclination here and rely on the other code to update that value?
            if (_ascentSettings.LaunchingToPlane)
                inclination = Math.Sign(inclination) * Core.Target.TargetOrbit.inclination;

            // FIXME: kinda need to break this up it is getting very magical with all the non-obvious ignored combinations of options
            Core.Glueball.SetTarget(peR, apR, attR, inclination, lan, AscentSettings.DesiredFPA, attachAltFlag, lanflag);
        }

        private double _pitchStartTime;

        private void DriveVerticalAscent()
        {
            //during the vertical ascent we just thrust straight up at max throttle
            VerticalHeadingTo(Core.Guidance.Heading);

            bool liftedOff = Vessel.LiftedOff() && !Vessel.Landed;

            if (!liftedOff)
            {
                Status = Localizer.Format("#MechJeb_Ascent_status12"); //"Awaiting liftoff"
                return;
            }

            if (VesselState.surfaceVelocity.magnitude > AscentSettings.PitchStartVelocity)
            {
                _mode           = AscentMode.PITCHPROGRAM;
                _pitchStartTime = MET;
                return;
            }

            double dv = AscentSettings.PitchStartVelocity - VesselState.surfaceVelocity.magnitude;
            Status = Localizer.Format("#MechJeb_Ascent_status13", $"{dv:F2}"); //Vertical ascent  <<1>>m/s to go
        }

        private void DrivePitchProgram()
        {
            double dt = MET - _pitchStartTime;
            double theta = dt * AscentSettings.PitchRate;
            double pitch = 90 - theta;

            // we need to initiate by at least 3 degrees, then transition to zerolift when srfvel catches up
            if (VesselState.currentPitch > SrfvelPitch() && VesselState.currentPitch < 87)
            {
                _mode = AscentMode.ZEROLIFT;
                return;
            }

            if (!AscentSettings.StagingTriggerFlag)
                Status = Localizer.Format("#MechJeb_Ascent_status15", $"{pitch - Core.Guidance.Pitch:F}"); //Pitch program <<1>>° to guidance
            else
                Status = $"Pitch Program until stage {AscentSettings.StagingTrigger.Val}";

            if (CheckForGuidanceTransition(pitch))
            {
                _mode = AscentMode.GUIDANCE;
                return;
            }

            AttitudeTo(pitch, Core.Guidance.Heading);
        }

        private bool CheckForGuidanceTransition(double pitch)
        {
            if (!MainBody.atmosphere) return true;

            if (!AscentSettings.StagingTriggerFlag)
            {
                if (pitch <= Core.Guidance.Pitch && Core.Guidance.IsStable()) return true;

                // dynamic pressure needs to fall by 10% before we level trigger
                if (VesselState.maxDynamicPressure > VesselState.dynamicPressure * 1.1)
                    if (VesselState.dynamicPressure < AscentSettings.DynamicPressureTrigger)
                        return true;
            }
            else
            {
                if (Core.Guidance.IsStable() && Vessel.currentStage <= AscentSettings.StagingTrigger) return true;
            }

            return false;
        }

        private void DriveZeroLift()
        {
            double pitch = SrfvelPitch();

            if (!AscentSettings.StagingTriggerFlag)
                Status = Localizer.Format("#MechJeb_Ascent_status14", $"{pitch - Core.Guidance.Pitch:F}"); //Gravity Turn <<1>>° to guidance
            else
                Status = $"Gravity Turn until stage {AscentSettings.StagingTrigger.Val}";

            if (CheckForGuidanceTransition(pitch))
            {
                _mode = AscentMode.GUIDANCE;
                return;
            }

            AttitudeTo(pitch, Core.Guidance.Heading);
        }

        // ------------------------------------------------------------------
        // 用 AscentPlanner 的剖面替代原来的三段（竖直 / 角速率 / 零攻角）：
        //   pitch 完全来自弹道文件，heading 仍由 MJ 决定（制导解优先，未就绪时用发射方位角兜底）
        //   剖面时间到点后切回第四阶段（稳定制导）
        // ------------------------------------------------------------------
        private void DriveTrackProfile()
        {
            bool liftedOff = Vessel.LiftedOff() && !Vessel.Landed;

            if (!liftedOff)
            {
                // 台上：竖直待发，和原来的竖直段一致
                VerticalHeadingTo(GuidanceHeading());
                Status = Localizer.Format("#MechJeb_Ascent_status12"); //"Awaiting liftoff"
                return;
            }

            double tEngine = EngineTime();

            if (tEngine >= _profile.Duration)
            {
                if (Core.Guidance.IsStable())
                {
                    _mode  = AscentMode.GUIDANCE;
                    Status = "剖面结束，切换到稳定制导";
                    return;
                }

                // 制导还没稳定：保持剖面最后一刻的俯仰角等它
                AttitudeTo(_profile.PitchAt(_profile.Duration), GuidanceHeading());
                Status = $"剖面已结束，等待制导稳定（{Core.Guidance.Status}）";
                return;
            }

            double pitch = _profile.PitchAt(tEngine);

            // 还基本竖直（剖面尚未真正开始转向）时用竖直姿态控制：
            // 这样在开始压头之前就把滚转摆到目标方位，转向后不会带着滚转偏差
            if (pitch > 89.9)
                VerticalHeadingTo(GuidanceHeading());
            else
                AttitudeTo(pitch, GuidanceHeading());

            Core.Thrust.TargetThrottle = 1.0F;

            Status = $"剖面跟踪 {tEngine:F1}/{_profile.Duration:F1}s  pitch {pitch:F1}°  " +
                     $"heading {GuidanceHeading():F0}°";
        }

        /// <summary>
        /// 发动机时间：用 MJ 的剩余燃烧时间反推，避免 vessel.launchTime 不准导致整体偏慢。
        /// 10 Hz 刷新 + 帧间线性外推（同一级里剩余时间 1 s/s 递减）。
        /// </summary>
        private double EngineTime()
        {
            double now = VesselState.time;

            if (!_engineHaveSample || now - _engineRefreshStamp >= EngineTimeRefresh)
            {
                if (TryReadRemainingBurnTime(out double remaining))
                {
                    _engineRemainingSample = remaining;
                    _engineSampleStamp     = now;
                    _engineHaveSample      = true;
                }

                _engineRefreshStamp = now;
            }

            if (!_engineHaveSample) return 0.0;

            double remainingNow = _engineRemainingSample - (now - _engineSampleStamp);
            double t            = _profile.Duration - remainingNow;

            return MuUtils.Clamp(t, 0.0, _profile.Duration);
        }

        /// <summary>累加当前级及后续级的剩余燃烧时间（只算上升段内的分级）</summary>
        private bool TryReadRemainingBurnTime(out double remaining)
        {
            remaining = 0.0;

            var vac = Core.StageStats.VacStats;

            if (vac == null || vac.Count == 0) return false;

            bool any = false;

            for (int i = 0; i < vac.Count; i++)
            {
                if (_profile.LastStage > 0 && vac[i].KSPStage < _profile.LastStage) continue;

                remaining += vac[i].DeltaTime;
                any        = true;
            }

            return any;
        }

        /// <summary>
        /// heading：制导解存在就用它（和 MJ 原三段一致）；还没有解时用发射方位角兜底
        /// （OrbitalManeuverCalculator.HeadingForLaunchInclination，含发射点纬度与自转）。
        /// </summary>
        private double GuidanceHeading()
        {
            if (Core.Guidance.Solution != null)
                return Core.Guidance.Heading;

            if (double.IsNaN(_fallbackHeading) || VesselState.time - _fallbackStamp > 10.0)
            {
                _fallbackHeading = OrbitalManeuverCalculator.HeadingForLaunchInclination(
                    Vessel.orbit, AscentSettings.DesiredInclination, AscentSettings.DesiredOrbitAltitude.Val);
                _fallbackStamp = VesselState.time;
            }

            return _fallbackHeading;
        }

        private void DriveGuidance()
        {
            if (Core.Guidance.Status == PVGStatus.FINISHED)
            {
                _mode = AscentMode.EXIT;
                return;
            }

            if (!Core.Guidance.IsStable())
            {
                double pitch = Math.Min(Math.Min(90, SrfvelPitch()), VesselState.vesselPitch);
                AttitudeTo(pitch, SrfvelHeading());
                Status = Localizer.Format("#MechJeb_Ascent_status16"); //"WARNING: Unstable Guidance"
            }
            else
            {
                double ang = Vector3d.Angle(Core.Guidance.Inertial, VesselState.forward);
                // FIXME: should be able to set status color to yellow for ang > 2 and red for ang > 5 or so
                Status = $"Stable Guidance: {ang:F}° deviation";
                AttitudeTo(Core.Guidance.Inertial);
            }
        }
    }
}
