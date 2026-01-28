using System;
using UnityEngine;

namespace TheGame.Manager
{
    
    public class Singleton<T> : MonoBehaviour where T : MonoBehaviour
    {
        public static T Instance
        {
            get
            {
                if (!Singleton<T>.instance)
                {

                    Singleton<T>.instance = (T)((object)UnityEngine.Object.FindObjectOfType(typeof(T)));
                    if (!Singleton<T>.instance)
                    {
                        Debug.LogWarning(typeof(T) + " is none.");
                        return null;
                    }

                }
                return Singleton<T>.instance;
            }
        }

        public static bool IsInstance()
        {
            return null != Singleton<T>.instance;
        }

        protected virtual void Awake()
        {
            this.CheckInstance();
        }

        protected virtual void OnDestroy()
        {
            if (!Singleton<T>.instance)
            {
                return;
            }
            if (this != Singleton<T>.Instance)
            {
                return;
            }
            Singleton<T>.instance = (T)((object)null);
        }

        protected bool CheckInstance()
        {
            if (this == Singleton<T>.Instance)
            {
                return true;
            }
            UnityEngine.Object.Destroy(this);
            return false;
        }

        private static T instance;
    }
}
