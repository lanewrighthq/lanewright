/** BPMN type names the tests use that no source file names; the ones the source names are in `BpmnTypes`. */
export const TestBpmnTypes = {
  timerDefinition: 'bpmn:TimerEventDefinition',
  scriptTask: 'bpmn:ScriptTask',
  textAnnotation: 'bpmn:TextAnnotation',
  association: 'bpmn:Association',
  group: 'bpmn:Group',
} as const;
