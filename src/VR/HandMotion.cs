using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The last few places (and turns) of something held, so a throw leaves the hand as fast as the hand was moving.
    /// </summary>
    internal sealed class HandMotion
    {
        private const int Size = 6;
        private readonly Vector3[] _positions = new Vector3[Size];
        private readonly Quaternion[] _rotations = new Quaternion[Size];
        private readonly float[] _times = new float[Size];
        private int _count, _next;

        /// <summary>A fresh start: taken into the hand.</summary>
        public void Clear() => _count = _next = 0;

        /// <summary>For tests: the samples so far no longer count, so a throw starts from rest.</summary>
        public void ForgetSamples() => _count = 0;

        public void Add(Vector3 position)
        {
            _positions[_next] = position;
            _times[_next] = Time.unscaledTime;
            Advance();
        }

        public void Add(Vector3 position, Quaternion rotation)
        {
            _positions[_next] = position;
            _rotations[_next] = rotation;
            _times[_next] = Time.unscaledTime;
            Advance();
        }

        private void Advance()
        {
            _next = (_next + 1) % Size;
            _count = Mathf.Min(_count + 1, Size);
        }

        private int Newest => (_next + Size - 1) % Size;
        private int Oldest => _count < Size ? 0 : _next;

        /// <summary>How fast the hand was moving over the samples kept, or zero with too few.</summary>
        public Vector3 Velocity()
        {
            if (_count < 2) return Vector3.zero;
            int newest = Newest, oldest = Oldest;
            float span = _times[newest] - _times[oldest];
            return span > 1e-3f ? (_positions[newest] - _positions[oldest]) / span : Vector3.zero;
        }

        /// <summary>How fast, and about what, the hand was turning, in radians per second (world).</summary>
        public Vector3 Spin(float maxRadians)
        {
            if (_count < 2) return Vector3.zero;
            int newest = Newest, oldest = Oldest;
            float span = _times[newest] - _times[oldest];
            if (span < 1e-3f) return Vector3.zero;
            (_rotations[newest] * Quaternion.Inverse(_rotations[oldest])).ToAngleAxis(out float deg, out var axis);
            if (deg > 180f) deg -= 360f;
            if (float.IsNaN(axis.x) || float.IsInfinity(axis.x)) return Vector3.zero;
            return Vector3.ClampMagnitude(axis * (deg * Mathf.Deg2Rad / span), maxRadians);
        }
    }

    /// <summary>Each palm's speed, smoothed over the last few frames, for how hard a hand strikes a door or a lid.</summary>
    internal sealed class PalmSpeeds
    {
        private readonly Vector3[] _last = new Vector3[2];
        private readonly Vector3[] _velocity = new Vector3[2];
        private readonly bool[] _known = new bool[2];

        public Vector3 this[Hand hand] => _velocity[(int)hand];

        /// <summary>For tests: as if the hand were moving this way.</summary>
        public void Set(Hand hand, Vector3 velocity) => _velocity[(int)hand] = velocity;

        public void Track(Hand hand, float dt)
        {
            int h = (int)hand;
            var palm = VRHandPhysics.Palm(hand);
            if (_known[h] && dt > 1e-4f) _velocity[h] = Vector3.Lerp(_velocity[h], (palm - _last[h]) / dt, 0.5f);
            _last[h] = palm;
            _known[h] = VRInput.Get(hand).PoseValid;
            if (!_known[h]) _velocity[h] = Vector3.zero;
        }
    }
}
