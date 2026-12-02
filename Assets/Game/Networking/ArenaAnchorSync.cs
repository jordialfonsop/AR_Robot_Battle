using System;
using System.Collections.Generic;
using ARRB.Tracking;
using Unity.Netcode;
using UnityEngine;

namespace ARRB.Networking
{
    public enum ArenaAlignment
    {
        /// <summary>No arena frame yet.</summary>
        None,
        /// <summary>This headset calibrated the arena from the floor marker by itself.</summary>
        Marker,
        /// <summary>The arena follows the host's shared spatial anchor (same physical frame on every headset).</summary>
        SharedAnchor,
    }

    /// <summary>A Guid packed for NetworkVariable replication.</summary>
    public struct NetGuid : INetworkSerializeByMemcpy, IEquatable<NetGuid>
    {
        public ulong A, B;

        public static NetGuid From(Guid g)
        {
            var bytes = g.ToByteArray();
            return new NetGuid { A = BitConverter.ToUInt64(bytes, 0), B = BitConverter.ToUInt64(bytes, 8) };
        }

        public Guid ToGuid()
        {
            var bytes = new byte[16];
            BitConverter.GetBytes(A).CopyTo(bytes, 0);
            BitConverter.GetBytes(B).CopyTo(bytes, 8);
            return new Guid(bytes);
        }

        public bool IsEmpty => A == 0 && B == 0;
        public bool Equals(NetGuid o) => A == o.A && B == o.B;
        public override bool Equals(object obj) => obj is NetGuid o && Equals(o);
        public override int GetHashCode() => A.GetHashCode() ^ B.GetHashCode();
    }

    /// <summary>
    /// Puts every headset in the same physical arena frame.
    ///
    /// Host: once its <see cref="ArenaFrame"/> is calibrated from the floor marker, it creates a spatial anchor at
    /// the arena origin, saves it and shares it with a random group UUID (Meta group sharing; no user IDs needed),
    /// then publishes the anchor UUID. The host's arena then follows the anchor (drift-corrected).
    ///
    /// Clients: load the shared anchor by group UUID, localize it and make their arena follow it. Until then — or
    /// if anything fails (no network, Editor without a headset, anchor not found) — clients calibrate from the
    /// floor marker themselves, which also yields the same frame because the marker is the same physical object.
    /// </summary>
    public sealed class ArenaAnchorSync : NetworkBehaviour
    {
        [SerializeField] ArenaFrame arena;
        [SerializeField] bool useSharedAnchors = true;
        [SerializeField] float localizeTimeoutSeconds = 15f;

        readonly NetworkVariable<NetGuid> _group = new NetworkVariable<NetGuid>();
        readonly NetworkVariable<NetGuid> _anchorUuid = new NetworkVariable<NetGuid>();

        public ArenaAlignment Alignment
        {
            get
            {
                if (arena == null || !arena.IsCalibrated) return ArenaAlignment.None;
                return arena.IsFollowingAnchor && _boundAnchor != null ? ArenaAlignment.SharedAnchor : ArenaAlignment.Marker;
            }
        }

        public string Status { get; private set; } = "";

        OVRSpatialAnchor _boundAnchor;
        int _sharedForVersion = -1;
        bool _busy;
        Guid _loadedUuid;

        void Awake()
        {
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer)
            {
                _group.Value = NetGuid.From(Guid.NewGuid());
            }
            else
            {
                _anchorUuid.OnValueChanged += OnAnchorUuidChanged;
                if (!_anchorUuid.Value.IsEmpty) OnAnchorUuidChanged(default, _anchorUuid.Value);
            }
            Status = useSharedAnchors ? "waiting for arena calibration" : "shared anchors off (marker only)";
        }

        public override void OnNetworkDespawn()
        {
            _anchorUuid.OnValueChanged -= OnAnchorUuidChanged;
        }

        void Update()
        {
            if (!IsSpawned || !IsServer || !useSharedAnchors || arena == null || _busy) return;
            // Share whenever the host has a new marker calibration that isn't already anchor-backed.
            if (arena.IsCalibrated && !arena.IsFollowingAnchor && arena.CalibrationVersion != _sharedForVersion)
                HostShareAnchor();
        }

        // ------------------------------------------------------------ host
        async void HostShareAnchor()
        {
            _busy = true;
            _sharedForVersion = arena.CalibrationVersion;
            GameObject go = null;
            try
            {
                Status = "creating arena anchor...";
                go = new GameObject("ArenaSharedAnchor");
                go.transform.SetPositionAndRotation(arena.transform.position, arena.transform.rotation);
                var anchor = go.AddComponent<OVRSpatialAnchor>();
                if (!await anchor.WhenLocalizedAsync()) throw new Exception("anchor could not be created/localized");

                Status = "saving arena anchor...";
                var save = await anchor.SaveAnchorAsync();
                if (!save.Success) throw new Exception("save failed: " + save.Status);

                Status = "sharing arena anchor...";
                var share = await anchor.ShareAsync(_group.Value.ToGuid());
                if (!share.Success) throw new Exception("share failed: " + share.Status);

                if (_boundAnchor != null) Destroy(_boundAnchor.gameObject);
                _boundAnchor = anchor;
                go = null;   // keep it
                arena.FollowAnchor(anchor.transform);
                _sharedForVersion = arena.CalibrationVersion;
                _anchorUuid.Value = NetGuid.From(anchor.Uuid);
                Status = "arena anchor shared";
                Debug.Log($"[ARRB] Arena anchor {anchor.Uuid} shared to group {_group.Value.ToGuid()}");
            }
            catch (Exception e)
            {
                Status = "anchor sharing failed (" + e.Message + "); players use the floor marker";
                Debug.LogWarning("[ARRB] " + Status);
            }
            finally
            {
                if (go != null) Destroy(go);
                _busy = false;
            }
        }

        // ------------------------------------------------------------ client
        void OnAnchorUuidChanged(NetGuid previous, NetGuid current)
        {
            if (!useSharedAnchors || current.IsEmpty) return;
            ClientLoadAnchor(_group.Value.ToGuid(), current.ToGuid());
        }

        async void ClientLoadAnchor(Guid group, Guid uuid)
        {
            if (_busy || uuid == _loadedUuid) return;
            _busy = true;
            try
            {
                Status = "loading shared arena anchor...";
                var unbound = new List<OVRSpatialAnchor.UnboundAnchor>();
                var load = await OVRSpatialAnchor.LoadUnboundSharedAnchorsAsync(group, unbound);
                if (!load.Success) throw new Exception("load failed: " + load.Status);

                var match = unbound.Find(u => u.Uuid == uuid);
                if (match.Uuid != uuid) throw new Exception($"anchor not found ({unbound.Count} in group)");

                Status = "localizing shared arena anchor...";
                if (!match.Localized && !await match.LocalizeAsync(localizeTimeoutSeconds))
                    throw new Exception("could not localize (look around the arena)");

                var go = new GameObject("ArenaSharedAnchor");
                var anchor = go.AddComponent<OVRSpatialAnchor>();
                match.BindTo(anchor);
                if (_boundAnchor != null) Destroy(_boundAnchor.gameObject);
                _boundAnchor = anchor;
                _loadedUuid = uuid;
                arena.FollowAnchor(go.transform);
                Status = "aligned to host's arena anchor";
                Debug.Log($"[ARRB] Arena aligned to shared anchor {uuid}");
            }
            catch (Exception e)
            {
                Status = "shared anchor unavailable (" + e.Message + "); using the floor marker";
                Debug.LogWarning("[ARRB] " + Status);
                if (arena != null && !arena.IsCalibrated && !arena.IsCalibrating) arena.BeginCalibration();
            }
            finally
            {
                _busy = false;
            }
        }
    }
}
