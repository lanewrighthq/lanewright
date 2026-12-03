import { is } from 'bpmn-js/lib/util/ModelUtil';
import type { ModdleElement } from 'bpmn-js/lib/model/Types';
import extModdleJson from '../../ext-moddle.json';

export interface ModdleDescriptor {
  name: string;
  uri: string;
  prefix: string;
  types: readonly {
    name: string;
    extends: readonly string[];
    properties: readonly { name: string; isAttr: boolean; type: string }[];
  }[];
}

/** The engine's `ext:` attributes, as the modeler loads them (the file the C# parser is tested against). */
export const extModdle: ModdleDescriptor = extModdleJson;

/** `prefix:name`, as an ext attribute is written in the XML. */
export function qualifiedNameOf(name: string): string {
  return `${extModdle.prefix}:${name}`;
}

export interface ExtProperty {
  name: string;
  /** `prefix:name`, as written in the XML. */
  qualifiedName: string;
}

/** The `ext:` attributes the element can have, in moddle order; none for an element without ext types. */
export function extPropertiesFor(businessObject: ModdleElement): readonly ExtProperty[] {
  return extModdle.types
    .filter((type) => type.extends.some((base) => is(businessObject, base)))
    .flatMap((type) => type.properties.filter((property) => property.isAttr))
    .map((property) => ({
      name: property.name,
      qualifiedName: qualifiedNameOf(property.name),
    }));
}
