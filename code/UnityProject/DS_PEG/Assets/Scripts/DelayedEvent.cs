using UnityEngine;
using UnityEngine.Events;

public class DelayedEvent : MonoBehaviour
{
    public UnityEvent PlayThis;
    
    public void PlayThisEvent()
    {
        PlayThis.Invoke();
    }
}
