using Hikaria.ItemMarker.Handlers;
using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers;

public class LG_ComputerTerminal_Marker : ItemMarkerBase
{
	public LG_ComputerTerminal_Marker(IntPtr ptr) : base(ptr) { }

    [HideFromIl2Cpp]
    public override void SetupNavMarker(Component comp)
	{
		m_marker = GuiManager.NavMarkerLayer.PrepareGenericMarker(comp.gameObject);
		m_markerColor = Color.green;
		m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Zone;
		m_terminal = comp.Cast<LG_ComputerTerminal>();
		m_terminalItem = m_terminal.m_terminalItem.Cast<LG_GenericTerminalItem>();
		m_markerTitle = m_terminalItem.TerminalItemKey;
		m_markerStyle = eNavMarkerStyle.PlayerPingTerminal;
		m_markerAlwaysShowTitle = true;
		m_markerAlwaysShowDistance = true;
		m_markerShowPin = true;
		foreach (Collider collider in comp.GetComponentsInChildren<Collider>(true))
		{
			if (collider.GetComponent<PlayerPingTarget>() == null)
			{
				collider.gameObject.AddComponent<PlayerPingTarget>().m_pingTargetStyle = eNavMarkerStyle.PlayerPingTerminal;
			}
		}
		base.SetupNavMarker(comp);
	}

    [HideFromIl2Cpp]
    protected override void OnDevUpdate()
	{
		if (m_markerForceVisibleTimer >= Clock.Time)
		{
			AttemptInteract(eNavMarkerInteractionType.Show);
			return;
		}
        LG_Zone zone = LocalPlayerAgent?.CourseNode?.m_zone;
		if (zone == null)
		{
			AttemptInteract(eNavMarkerInteractionType.Hide);
			return;
		}
		if (CourseNode.m_zone.ID == zone.ID)
		{
			AttemptInteract(eNavMarkerInteractionType.Show);
			return;
		}
		AttemptInteract(eNavMarkerInteractionType.Hide);
	}

	private LG_ComputerTerminal m_terminal;
}
