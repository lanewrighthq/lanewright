export const NEW_PROCESS_ID = 'new-process';

const START_EVENT_ID = 'start';

// Fixed ids, unlike bpmn-js's createDiagram(), and executable: the engine runs only executable processes.
export function newDiagramXml(): string {
  return `<?xml version="1.0" encoding="UTF-8"?>
<bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" id="definitions" targetNamespace="http://bpmn.io/schema/bpmn">
  <bpmn:process id="${NEW_PROCESS_ID}" isExecutable="true">
    <bpmn:startEvent id="${START_EVENT_ID}" />
  </bpmn:process>
  <bpmndi:BPMNDiagram id="diagram">
    <bpmndi:BPMNPlane id="plane" bpmnElement="${NEW_PROCESS_ID}">
      <bpmndi:BPMNShape id="${START_EVENT_ID}_di" bpmnElement="${START_EVENT_ID}">
        <dc:Bounds x="179" y="159" width="36" height="36" />
      </bpmndi:BPMNShape>
    </bpmndi:BPMNPlane>
  </bpmndi:BPMNDiagram>
</bpmn:definitions>`;
}
