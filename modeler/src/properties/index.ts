import { provide } from '../modeler/provide';
import { EnginePropertiesProvider } from './EnginePropertiesProvider';

export { GroupIds, KEPT_BASE_GROUPS } from './EnginePropertiesProvider';

export const EnginePropertiesModule: ModuleDeclaration = {
  __init__: ['enginePropertiesProvider'],
  enginePropertiesProvider: provide(EnginePropertiesProvider),
};
