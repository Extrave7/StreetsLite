using System;
using EFT;
using UnityEngine;

namespace StreetsLite
{
    // Drive the local body so environment, culling and camera all follow the same position.
    internal sealed class Flight
    {
        readonly Action<string> log;
        Player player;
        ICharacterController controller;
        bool previousIgnored;
        bool previousCollisions;
        Vector3 origin;
        Vector3 position;
        public bool Active => controller != null;

        public Flight(Action<string> logger) => log = logger;

        public void Tick(Player local, bool allow, float speed)
        {
            if (!local || !local.IsYourPlayer || local.HealthController == null || !local.HealthController.IsAlive)
            {
                Stop(false);
                return;
            }
            if (Active && (player != local || controller != local.CharacterController)) Stop(false);
            if (!allow)
            {
                Stop(true);
                return;
            }
            bool input = Application.isFocused && !local.IsInventoryOpened && !Cursor.visible && Time.timeScale > 0f;
            if (input && Input.GetKeyDown(KeyCode.F4) && !Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt))
            {
                if (Active)
                {
                    Stop(true);
                    return;
                }
                if (local.MovementContext == null || local.IsInPronePose) return;
                var body = local.CharacterController;
                if (body is SimpleCharacterController simple)
                {
                    previousIgnored = simple.IsMoveIgnored;
                    simple.IsMoveIgnored = true;
                }
                else if (body is PlayerCharacterController)
                {
                    previousCollisions = body.detectCollisions;
                    body.detectCollisions = false;
                }
                else
                {
                    log("F4 unavailable for controller: " + body?.GetType().Name);
                    return;
                }
                player = local;
                controller = body;
                origin = position = local.MovementContext.TransformPosition;
                log("F4 flight on");
            }
            if (!Active) return;
            if (input)
            {
                var forward = Vector3.ProjectOnPlane(player.LookDirection, Vector3.up).normalized;
                var right = Vector3.Cross(Vector3.up, forward);
                var move = forward * Axis(KeyCode.W, KeyCode.S) + right * Axis(KeyCode.D, KeyCode.A)
                    + Vector3.up * Axis(KeyCode.Space, KeyCode.LeftControl);
                float scale = Input.GetKey(KeyCode.LeftShift) ? 3f : 1f;
                position += move.normalized * (speed * scale * Mathf.Min(Time.unscaledDeltaTime, 0.1f));
            }
            if (controller is SimpleCharacterController simpleBody)
            {
                simpleBody.IsMoveIgnored = true;
                simpleBody.isGrounded = true;
            }
            SetPosition(position);
        }

        static int Axis(KeyCode plus, KeyCode minus) =>
            (Input.GetKey(plus) ? 1 : 0) - (Input.GetKey(minus) ? 1 : 0);

        void SetPosition(Vector3 point)
        {
            var movement = player.MovementContext;
            if ((movement.TransformPosition - point).sqrMagnitude > 0.000001f)
                player.Teleport(point, false);
            movement.FreefallTime = 0f;
            movement.FallHeight = 0f;
            movement.IsGrounded = true;
            movement.ResetFlying();
        }

        Vector3 Landing()
        {
            int mask = player.MovementContext.GroundMask;
            if (Physics.Raycast(position + Vector3.up * 0.25f, Vector3.down, out RaycastHit hit,
                                250f, mask, QueryTriggerInteraction.Ignore) && hit.normal.y >= 0.65f)
            {
                var feet = hit.point + Vector3.up * 0.06f;
                float radius = Mathf.Max(0.22f, controller.radius);
                float height = Mathf.Max(1.8f, controller.height);
                if (!Physics.CheckCapsule(feet + Vector3.up * radius, feet + Vector3.up * (height - radius),
                                          radius, mask, QueryTriggerInteraction.Ignore)) return feet;
            }
            log("No clear landing below, returning to takeoff point");
            return origin;
        }

        public void Stop(bool land)
        {
            if (!Active) return;
            try
            {
                if (land && player && player.MovementContext != null) SetPosition(Landing());
            }
            finally
            {
                var previous = controller;
                controller = null;
                if (previous is SimpleCharacterController simple && simple) simple.IsMoveIgnored = previousIgnored;
                else if (previous is PlayerCharacterController && player) previous.detectCollisions = previousCollisions;
                player = null;
                log("F4 flight off");
            }
        }
    }
}
