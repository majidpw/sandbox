using System;
using UnityEngine;
namespace QuestSandbox {
public sealed class WorldButton:MonoBehaviour {
    public Action action; public Action<bool> onHover; float last=-10; Material normal; Renderer rend;
    public void Press(){if(Time.unscaledTime-last<.45f)return;last=Time.unscaledTime;action?.Invoke();}
    // Highlight while a pointer ray is on the button.
    public void SetHover(bool on){
        if(!rend){rend=GetComponent<Renderer>();if(!rend)return;normal=rend.sharedMaterial;}
        rend.sharedMaterial=on?Visuals.Unlit(new Color(.25f,.65f,.85f)):normal;
        onHover?.Invoke(on);
    }
    void OnCollisionEnter(Collision c){if(c.gameObject.layer==8)Press();}
    void OnTriggerEnter(Collider c){if(c.gameObject.layer==8)Press();}
}
}
