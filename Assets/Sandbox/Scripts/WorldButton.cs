using System;
using UnityEngine;
namespace QuestSandbox {
// Pressable world-space control: pointer + trigger/pinch, or direct touch with a fingertip (layer 8).
// Gives hover highlight, a click sound and a short press "punch" for feedback.
public sealed class WorldButton:MonoBehaviour {
    public Action action; public Action<bool> onHover; float last=-10, punch; Material normal; Renderer rend; Vector3 baseScale; bool scaled;
    public void Press(){
        if(Time.unscaledTime-last<.45f)return;last=Time.unscaledTime;
        VRUI.Click(transform.position);punch=1;
        action?.Invoke();
    }
    // Highlight while a pointer ray is on the button.
    public void SetHover(bool on){
        if(!rend){rend=GetComponent<Renderer>();if(!rend)return;normal=rend.sharedMaterial;}
        rend.sharedMaterial=on?Visuals.Unlit(VRUI.HoverColor):normal;
        if(on)VRUI.Hover(transform.position);
        onHover?.Invoke(on);
    }
    void Update(){
        if(punch<=0)return;
        if(!scaled){baseScale=transform.localScale;scaled=true;}
        punch=Mathf.Max(0,punch-Time.unscaledDeltaTime*8f);
        transform.localScale=baseScale*(1-.06f*Mathf.Sin(punch*Mathf.PI));
    }
    void OnCollisionEnter(Collision c){if(c.gameObject.layer==8)Press();}
    void OnTriggerEnter(Collider c){if(c.gameObject.layer==8)Press();}
}
}
