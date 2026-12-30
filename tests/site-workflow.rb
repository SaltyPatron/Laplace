require 'yaml'
require 'minitest/autorun'
require 'tmpdir'
require 'fileutils'
require 'open3'

class SiteWorkflow < Minitest::Test
  def setup
    @workflow = YAML.load_file(File.expand_path('../.github/workflows/laplace.yml', __dir__))
    @jobs = @workflow.fetch('jobs')
    @activate = YAML.load_file(File.expand_path('../.github/workflows/promote-product.yml', __dir__)).fetch('jobs').fetch('activate')
  end

  def test_production_requires_cloud_qualification_and_successful_staging_activation
    assert_equal 'deliver', @jobs.fetch('cloud-host').fetch('needs')
    assert_equal %w[inventory deliver cloud-host], @jobs.fetch('production-build').fetch('needs')
    production = @jobs.fetch('production')
    assert_equal %w[deliver production-build], production.fetch('needs')
    %w[deliver production-build].each { |name| assert_includes production.fetch('if'), "needs.#{name}.result == 'success'" }
    assert_includes @jobs.fetch('cloud-host').fetch('if'), "inputs.qualify_cloud || github.event_name == 'push' || inputs.promote"
    assert_equal './.github/workflows/promote-product.yml', production.fetch('uses')
    assert_equal '${{ needs.production-build.outputs.bundle-id }}', production.dig('with', 'bundle-id')
    refute @jobs.key?('stage-candidate')
    assert_equal 'production', @activate.fetch('runs-on').last
    assert_equal 'production', production.dig('with', 'target')
    [@jobs.fetch('deliver'), @jobs.fetch('production-build'), @activate].each do |job|
      refute job.fetch('steps').any? { |step| step['continue-on-error'] }
    end
  end

  def test_hosting_migration_precedes_publication_and_readback
    runs = @activate.fetch('steps').filter_map { |step| step['run'] }
    deploy = runs.index('deploy/linux/site.sh receive migrate_app publish restart')
    smoke = runs.index('deploy/linux/site.sh smoke')
    refute_nil deploy
    refute_nil smoke
    connector = runs.index('bash deploy/linux/activate-connector.sh "$SITE"')
    assert_operator deploy, :<, connector
    assert_operator connector, :<, smoke
  end

  def test_lease_release_waits_for_cloud_qualification_and_handles_failure
    release = @jobs.fetch('cloud-host-release')
    assert_equal %w[deliver cloud-host production-build production retire-bundle], release.fetch('needs')
    controller = release.fetch('steps').find { |step| step.dig('with', 'path') == '.cloud-controller' }
    assert_equal '${{ needs.deliver.outputs.operations-revision }}', controller.dig('with', 'ref')
    assert_includes release.fetch('if'), 'always()'
  end

  def test_storage_controller_uses_the_locked_revision_on_all_hosts
    components = YAML.load_file(File.expand_path('../.github/actions/components/action.yml', __dir__))
    storage = YAML.load_file(File.expand_path('../.github/actions/storage/action.yml', __dir__))
    selector = components.dig('runs', 'steps').find { |step| step['id'] == 'lock' }
    assert_includes selector.fetch('run'), 'LAPLACE_OPERATIONS_REVISION=$revision'
    steps = storage.dig('runs', 'steps')
    assert_includes steps.find { |step| step['id'] == 'controller' }.fetch('run'), 'LAPLACE_OPERATIONS_REVISION'
    assert_equal '${{ steps.controller.outputs.revision }}', steps.find { |step| step['uses']&.start_with?('actions/checkout@') }.dig('with', 'ref')
    assert_equal '${{ needs.deliver.outputs.operations-revision }}', @jobs.dig('production', 'with', 'operations-revision')
    assert_equal '${{ inputs.operations-revision }}', @activate.dig('env', 'LAPLACE_OPERATIONS_REVISION')
  end

  def test_workflows_use_our_runners_and_private_storage
    Dir[File.expand_path('../.github/{workflows,actions}/**/*.{yaml,yml}', __dir__)].each do |path|
      text = File.read(path)
      refute_match %r{(?:upload|download)-artifact|actions/cache@|gh\s+(?:release\s+(?:create|upload|download)|run\s+download)|uploads\.github\.com|LAPLACE_ARTIFACT_UPLOAD}i, text, path
      YAML.load_file(path).fetch('jobs', {}).each_value do |job|
        if job['uses']
          assert job['uses'].start_with?('./.github/workflows/'), path
        else
          assert_includes Array(job.fetch('runs-on')), 'self-hosted', path
        end
      end
    end
  end

  def test_private_production_delta_and_cleanup
    publish = @jobs.dig('production-build', 'steps').find { |s| s['run'] == 'bash deploy/linux/private-delivery.sh publish' }
    assert_equal '${{ steps.bundle.outputs.identity }}', publish.dig('env', 'BUNDLE_ID')
    assert_equal '${{ steps.bundle.outputs.sha256 }}', publish.dig('env', 'LAPLACE_BUNDLE_SHA256')
    assert_equal '${{ steps.bundle.outputs.path }}', publish.dig('env', 'ARCHIVE')
    fetch = @activate.fetch('steps').find { |s| s['run'] == 'bash deploy/linux/private-delivery.sh fetch' }
    assert_equal '${{ inputs.bundle-id }}', fetch.dig('env', 'BUNDLE_ID')
    assert_equal %w[production-build production], @jobs.dig('retire-bundle', 'needs')
    assert_includes @jobs.dig('retire-bundle','if'), 'always()'
    assert_equal 'bash deploy/linux/private-delivery.sh retire', @jobs.dig('retire-bundle','steps').last['run']
    assert_equal '${{ steps.bundle.outputs.sha256 }}', @jobs.dig('production-build', 'outputs', 'bundle-sha256')
    assert_equal '${{ needs.production-build.outputs.bundle-sha256 }}', @jobs.dig('production', 'with', 'bundle-sha256')
    assert_equal '${{ inputs.bundle-sha256 }}', @activate.dig('env', 'LAPLACE_BUNDLE_SHA256')
  end

  def test_delivery_is_automatic_and_accepts_verified_component_promotions
    triggers = @workflow.fetch('on') { @workflow.fetch(true) }
    assert_equal ['main'], triggers.fetch('push').fetch('branches')
    assert triggers.fetch('workflow_dispatch').fetch('inputs').key?('promote')
    assert triggers.fetch('workflow_dispatch').fetch('inputs').key?('operations_revision')
    lock = @jobs.fetch('deliver').fetch('steps').find { |step| step['id'] == 'component-lock' }
    assert_equal '${{ needs.components.outputs.operations }}', lock.dig('with', 'operations-revision')
    assert_equal '${{ inputs.operations_revision }}', @jobs.fetch('components').fetch('steps').find { |s| s['id']=='select' }.dig('env','OPERATIONS_REVISION')
    steps = @jobs.fetch('components').fetch('steps')
    watcher = steps.index { |s| s.dig('with', 'path') == '.ci-dependencies/Laplace-Operations' }
    assert_operator watcher, :<, steps.index { |s| s['id'] == 'select' }
    assert_equal false, steps[watcher].dig('with', 'persist-credentials')
    selector = File.read(File.expand_path('../deploy/linux/select-components.sh', __dir__))
    assert_includes selector, 'audit/watch-run.mjs'
    assert_includes selector, 'node "$watcher" "$repository" "$run"'
    refute_includes selector, 'gh run watch'
    refute triggers.key?('pull_request')
    paths = triggers.fetch('push').fetch('paths')
    assert_includes paths, '!tests/**'
    assert_includes paths, '!app/*.Tests/**'
    assert_includes paths, '!web/scripts/verify-*.mjs'
    assert_equal false, @workflow.fetch('concurrency').fetch('cancel-in-progress')
    assert_equal 'max', @workflow.fetch('concurrency').fetch('queue')
    refute @jobs.key?('mainline-qualification')
    groups = %w[deliver production-build production].map do |name|
      concurrency = @jobs.fetch(name).fetch('concurrency')
      assert_equal false, concurrency.fetch('cancel-in-progress')
      concurrency.fetch('group')
    end
    assert_equal groups.uniq, groups
    operator = YAML.load_file(File.expand_path('../.github/workflows/product-operator.yml', __dir__))
    assert (operator['on'] || operator[true]).key?('workflow_dispatch')
  end

  def test_regression_suites_require_dispatch_and_activation_has_one_lock
    verify = YAML.load_file(File.expand_path('../.github/workflows/verify.yml', __dir__))
    assert_equal ['workflow_dispatch'], (verify['on'] || verify[true]).keys
    assert_includes verify.dig('jobs', 'verify', 'steps').map { |step| step['run'] }, 'deploy/linux/site.sh checks'
    steps = verify.dig('jobs', 'verify', 'steps')
    components = steps.find { |step| step['uses'] == './.github/actions/components' }
    assert_equal '${{ steps.installed.outputs.revision }}', components.dig('with', 'operations-revision')
    assert_operator steps.index { |step| step['run'] == 'deploy/linux/site.sh readback' }, :<,
                    steps.index { |step| step['id'] == 'build' }
    runs = @jobs.fetch('deliver').fetch('steps').filter_map { |step| step['run'] }
    phases = runs.flat_map(&:lines).map(&:strip).grep(%r{\Adeploy/linux/site.sh }).map { |run| run.delete_prefix('deploy/linux/site.sh ') }
    assert_equal ['externals build', 'install database extensions migrate', 'seal_caches', 'app publish restart', 'smoke'], phases.first(5)
    refute @jobs.fetch('deliver').fetch('steps').find { |s| s.fetch('run', '').include?('site.sh app publish restart') }.key?('if')
    assert_equal 'deploy/linux/site.sh smoke', @jobs.dig('deliver', 'steps').find { |s| s['name'] == 'Read back' }.fetch('run')
    refute runs.any? { |run| run.include?('site.sh checks') }
  end

  def test_policy_pull_requests_run_on_the_repository_runner_and_never_for_forks
    policy = YAML.load_file(File.expand_path('../.github/workflows/ci-contract.yml', __dir__))
    assert (policy['on'] || policy[true]).key?('pull_request')
    contract = policy.fetch('jobs').fetch('contract')
    assert_equal ['self-hosted', 'laplace', 'Laplace', 'staging'], contract.fetch('runs-on')
    assert_includes contract.fetch('if'), 'github.event.pull_request.head.repo.full_name == github.repository'
    assert_equal 'read', policy.fetch('permissions').fetch('contents')
  end

  def test_product_maintenance_uses_the_selected_host_and_installed_lifecycle
    workflow = YAML.load_file(File.expand_path('../.github/workflows/product-operator.yml', __dir__))
    job = workflow.fetch('jobs').fetch('operator')
    assert_equal ['self-hosted', 'laplace', '${{ inputs.target }}'], job.fetch('runs-on')
    refute job.key?('uses'), 'maintenance must not enter the retired source delivery chain'
    assert_equal false, job.fetch('concurrency').fetch('cancel-in-progress')
    step = job.fetch('steps').find { |candidate| candidate['env']&.key?('OPERATION') }
    assert_equal '${{ inputs.operation }}', step.fetch('env').fetch('OPERATION')
    assert_equal '${{ inputs.stockfish_source }}', step.fetch('env').fetch('LAPLACE_STOCKFISH_SOURCE')
    assert_includes step.fetch('run'), 'bash deploy/linux/site.sh "$OPERATION"'
    assert_includes step.fetch('run'), 'set -euo pipefail'
  end

  def test_active_runtime_changes_are_not_ignored
    triggers = @workflow['on'] || @workflow[true]
    push = triggers.fetch('push')
    if push.key?('paths')
      assert_includes push.fetch('paths'), '**'
      ignored = push.fetch('paths').select { |pattern| pattern.start_with?('!') }.map { |pattern| pattern.delete_prefix('!') }
    else
      ignored = push.fetch('paths-ignore')
    end
    %w[deploy/linux/site.sh scripts/web-artifact.py app/Laplace.Migrations/Program.cs db/schema/example.sql engine/core/src/example.c].each do |path|
      refute ignored.any? { |pattern| File.fnmatch?(pattern, path, File::FNM_PATHNAME | File::FNM_DOTMATCH) }, path
    end
  end

  def test_full_qualification_stays_explicit_and_uses_the_host_lifecycle
    audit = YAML.load_file(File.expand_path('../.github/workflows/full-qualification.yml', __dir__))
    triggers = audit['on'] || audit[true]
    assert triggers.key?('workflow_dispatch')
    refute triggers.key?('schedule')
    settings = audit.fetch('jobs').fetch('qualify').fetch('with')
    assert_equal 'qualification', settings.fetch('operation')
    internal = YAML.load_file(File.expand_path('../.github/workflows/product-stage.yml', __dir__))
    job = internal.fetch('jobs').fetch('stage')
    assert_equal @jobs.fetch('deliver').fetch('concurrency'), job.fetch('concurrency')
    assert_equal ['self-hosted', 'laplace', 'Laplace', 'staging'], job.fetch('runs-on')
    refute job.fetch('env').keys.any? { |key| key.match?(/SECRET|TOKEN|API_KEY/) }
    step = job.fetch('steps').find { |s| s.fetch('run', '').include?('site.sh') }
    assert_includes step.fetch('run'), 'bash deploy/linux/site.sh "$OPERATION"'
    assert_includes step.fetch('run'), 'set -euo pipefail'
  end

  def test_benchmark_targets_the_selected_host
    workflow = YAML.load_file(File.expand_path('../.github/workflows/benchmark-evidence.yml', __dir__))
    runners = workflow.fetch('jobs').values.map { |job| job.fetch('runs-on') }
    assert_equal [['self-hosted', 'laplace', '${{ inputs.host }}']], runners
    refute workflow.key?('concurrency')
  end

  def test_status_step_propagates_failure_and_requires_a_report
    workflow = YAML.load_file(File.expand_path('../.github/workflows/product-operator.yml', __dir__))
    step = workflow.fetch('jobs').fetch('verify').fetch('steps').find do |item|
      item['name'] == 'Read installed configuration and target connectivity'
    end
    Dir.mktmpdir('status-step-') do |root|
      FileUtils.mkdir_p(File.join(root, 'deploy/linux'))
      script = File.join(root, 'deploy/linux/site.sh')
      ["exit 23\n", "exit 0\n"].each do |body|
        File.write(script, body)
        out, error, status = Open3.capture3('bash', '-e', '-c', step.fetch('run'), chdir: root)
        refute status.success?, "Accepted failed or empty status: #{out} #{error}"
      end
      File.write(script, "printf '%s\\n' '{\"host\":\"fixture\",\"app_dir\":\"/fixture/app\"}'\n")
      out, error, status = Open3.capture3('bash', '-e', '-c', step.fetch('run'), chdir: root)
      assert status.success?, "Rejected valid status: #{out} #{error}"
    end
  end
end
