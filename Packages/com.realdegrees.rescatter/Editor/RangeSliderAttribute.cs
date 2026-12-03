using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Rescatter
{
  /// <summary>Shows a Vector2 as a from-to range: one slider with two handles between the limits, and the two values.</summary>
  public sealed class RangeSliderAttribute : PropertyAttribute
  {
    public readonly float Min, Max;

    public RangeSliderAttribute(float min, float max)
    {
      Min = min;
      Max = max;
    }
  }

  [CustomPropertyDrawer(typeof(RangeSliderAttribute))]
  sealed class RangeSliderDrawer : PropertyDrawer
  {
    const float FieldWidth = 48f;

    public override VisualElement CreatePropertyGUI(SerializedProperty property)
    {
      if (property.propertyType != SerializedPropertyType.Vector2) return null;
      var range = (RangeSliderAttribute)attribute;
      var slider = new MinMaxSlider(preferredLabel ?? property.displayName, property.vector2Value.x, property.vector2Value.y,
        range.Min, range.Max) { tooltip = property.tooltip };
      slider.AddToClassList(BaseField<Vector2>.alignedFieldUssClassName);
      slider.style.flexGrow = 1f;
      slider.style.flexShrink = 1f;
      var from = new FloatField { style = { width = FieldWidth, flexShrink = 0f } };
      var to = new FloatField { style = { width = FieldWidth, flexShrink = 0f } };
      var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
      row.Add(slider);
      row.Add(from);
      row.Add(to);
      slider.BindProperty(property);
      void Show(Vector2 v)
      {
        from.SetValueWithoutNotify(v.x);
        to.SetValueWithoutNotify(v.y);
      }
      Show(property.vector2Value);
      slider.RegisterValueChangedCallback(e => Show(e.newValue));
      void Write(float a, float b)
      {
        property.serializedObject.Update();
        property.vector2Value = new Vector2(Mathf.Min(a, b), Mathf.Max(a, b));
        property.serializedObject.ApplyModifiedProperties();
      }
      from.RegisterValueChangedCallback(e => Write(e.newValue, property.vector2Value.y));
      to.RegisterValueChangedCallback(e => Write(property.vector2Value.x, e.newValue));
      return row;
    }
  }
}
