using UnityEngine;

/// <summary>Front-end base for GPU variants: adds the compute shader reference.</summary>
public abstract class GpuGeneratorBase : WfcGeneratorBase
{
    [Header("GPU")]
    [SerializeField] protected ComputeShader shader;
}
