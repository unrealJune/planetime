// The layer is a class of MapLibre's, and on iOS that comes as a Swift package which @maplibre/maplibre-react-native
// gives only to its own pod. This gives it to ours as well.
const { withPodfile } = require('expo/config-plugins');

const AFTER = '    $MLRN.post_install(installer)\n';
const OURS = `    installer.pods_project.targets.select { |t| t.name == 'PlanetimePlanes' }.each do |t|
      $MLRN._add_spm_to_target(installer.pods_project, t, $MLRN_SPM_SPEC[:url], $MLRN_SPM_SPEC[:requirement], $MLRN_SPM_SPEC[:product_name])
    end
`;

module.exports = (config) =>
  withPodfile(config, (config) => {
    const { contents } = config.modResults;
    if (contents.includes(OURS)) return config;
    if (!contents.includes(AFTER))
      throw new Error('planetime-planes: MapLibre is not in the Podfile.');
    config.modResults.contents = contents.replace(AFTER, AFTER + OURS);
    return config;
  });
