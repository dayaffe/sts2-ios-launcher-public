using System;
using System.Collections.Generic;
using Godot;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

/// <summary>
/// Keeps hand cards on their portrait paths when the game re-lays out the hand for a desktop.
/// The game's layout (<c>NPlayerHand.RefreshLayout</c>) runs on every card drawn, played, focused, cancelled, or removed
/// and gives every card a desktop target, about 490 units below its portrait slot; setting a target moves the card one
/// animation step at once before the portrait pass can retarget it. Recording each card's rendered place (at
/// <c>ProcessFrame</c> and <c>FramePreDraw</c>) lets us restore any card whose target the game overwrote and clamp
/// slow-frame lerp overshoots so remaining cards glide monotonically toward their portrait slots.
/// </summary>
internal sealed class HandStillness
{
    private readonly Dictionary<ulong, Place> _records = new();
    private int _passes;

    /// <summary>
    /// For the <c>phone-notes</c> proof run only: restores a card only when its own slot did not change, so the proof can
    /// contrast the old rule with the current one. Never set outside that proof.
    /// </summary>
    internal static bool ProofOldRule;

    private struct Place
    {
        public Vector2 Target;
        public Vector2 TargetScale;
        public float TargetAngle;
        public Vector2 Position;
        public Vector2 Scale;
        public float Rotation;
        public ulong Frame;
    }

    /// <summary>
    /// Before setting the holder's target to its slot: when the last pass (this frame or the one before) left the holder
    /// with a portrait target and the game has overwritten it since, put the holder back where that pass left it.
    /// A record from an older frame (the card was held, or out of the hand) is not used: the card starts from where it is.
    /// </summary>
    public bool RestoreIfRetargeted(
        Control holder,
        Vector2 slot,
        Vector2 currentTarget,
        Vector2 currentTargetScale,
        float currentTargetAngle)
    {
        if (!_records.TryGetValue(holder.GetInstanceId(), out Place record))
            return false;

        bool retargeted = PortraitCombatMath.WasHandCardRetargeted(
            hasRecord: true,
            record.Frame,
            Engine.GetProcessFrames(),
            record.Target.X,
            record.Target.Y,
            record.TargetScale.X,
            record.TargetAngle,
            currentTarget.X,
            currentTarget.Y,
            currentTargetScale.X,
            currentTargetAngle,
            slot.X,
            slot.Y,
            legacySameSlotOnly: ProofOldRule);

        if (!retargeted)
            return false;

        holder.Position = record.Position;
        holder.Scale = record.Scale;
        holder.RotationDegrees = record.Rotation;
        return true;
    }

    /// <summary>
    /// Clamps a moving card that stepped past its unchanged portrait target on a slow frame (<c>dt * speed &gt; 1</c>).
    /// </summary>
    public void ClampOvershoot(Control holder, Vector2 targetPos, Vector2 targetScale, float targetAngle)
    {
        if (!_records.TryGetValue(holder.GetInstanceId(), out Place record))
            return;

        ulong frame = Engine.GetProcessFrames();
        if (frame < record.Frame || frame - record.Frame > 1UL)
            return;
        if ((record.Target - targetPos).LengthSquared() > 0.25f)
            return;

        (float clampedX, float clampedY) = PortraitCombatMath.ClampOvershootTowardTarget(
            record.Position.X,
            record.Position.Y,
            holder.Position.X,
            holder.Position.Y,
            targetPos.X,
            targetPos.Y);
        if (clampedX != holder.Position.X || clampedY != holder.Position.Y)
            holder.Position = new Vector2(clampedX, clampedY);

        float clampedScaleX = PortraitCombatMath.ClampScalarOvershoot(record.Scale.X, holder.Scale.X, targetScale.X, 0.002f);
        float clampedScaleY = PortraitCombatMath.ClampScalarOvershoot(record.Scale.Y, holder.Scale.Y, targetScale.Y, 0.002f);
        if (clampedScaleX != holder.Scale.X || clampedScaleY != holder.Scale.Y)
            holder.Scale = new Vector2(clampedScaleX, clampedScaleY);

        float clampedAngle = PortraitCombatMath.ClampScalarOvershoot(record.Rotation, holder.RotationDegrees, targetAngle, 0.05f);
        if (MathF.Abs(clampedAngle - holder.RotationDegrees) > 0.0001f)
            holder.RotationDegrees = clampedAngle;
    }

    /// <summary>After setting the holder's target to its slot: records the portrait target and where the holder is now.</summary>
    public void Record(Control holder, Vector2 target, Vector2 targetScale, float targetAngle)
    {
        _records[holder.GetInstanceId()] = new Place
        {
            Target = target,
            TargetScale = targetScale,
            TargetAngle = targetAngle,
            Position = holder.Position,
            Scale = holder.Scale,
            Rotation = holder.RotationDegrees,
            Frame = Engine.GetProcessFrames(),
        };
        if (++_passes % 600 == 0)
        {
            var dead = new List<ulong>();
            foreach (ulong id in _records.Keys)
                if (!GodotObject.IsInstanceIdValid(id)) dead.Add(id);
            foreach (ulong id in dead) _records.Remove(id);
        }
    }

    public void Forget(Control holder) => _records.Remove(holder.GetInstanceId());
}
