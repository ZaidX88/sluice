#!/usr/bin/env bash
# Puts an issue or pull request on the Sluice project board (if it isn't there yet) and sets its Status column.
#
#   project-status.sh <node id of the issue or pull request> <Triage|Ready|In progress|In review|Done>
#
# Needs GH_TOKEN with the "project" scope (the PROJECT_TOKEN secret): a project owned by a personal account can't be
# changed with the workflow's own token. PROJECT_OWNER and PROJECT_NUMBER name the board (defaults: the repository
# owner's project 1). Only reads and writes project data through the API; it never runs code from a pull request.
set -euo pipefail

content_id="$1"
status="$2"
owner="${PROJECT_OWNER:-${GITHUB_REPOSITORY_OWNER:?}}"
number="${PROJECT_NUMBER:-1}"

project=$(gh api graphql -f query='
  query($owner: String!, $number: Int!) {
    user(login: $owner) {
      projectV2(number: $number) {
        id
        field(name: "Status") { ... on ProjectV2SingleSelectField { id options { id name } } }
      }
    }
  }' -f owner="$owner" -F number="$number" --jq '.data.user.projectV2')

project_id=$(jq -r '.id' <<<"$project")
field_id=$(jq -r '.field.id' <<<"$project")
option_id=$(jq -r --arg s "$status" '.field.options[] | select(.name == $s) | .id' <<<"$project")
if [ -z "$option_id" ]; then
  echo "The board has no \"$status\" column" >&2
  exit 1
fi

# The board item of the content, if it has one (empty otherwise).
find_item() {
  gh api graphql -f query='
    query($content: ID!) {
      node(id: $content) {
        ... on Issue { projectItems(first: 50) { nodes { id project { id } } } }
        ... on PullRequest { projectItems(first: 50) { nodes { id project { id } } } }
      }
    }' -f content="$content_id" \
    --jq "first(.data.node.projectItems.nodes[] | select(.project.id == \"$project_id\") | .id)"
}

# Puts the content on the board and prints its item id. Adding content that is already on the board usually returns
# the existing item, but when the add races with the board's own auto-add (a pull request that has just been opened)
# GitHub answers "Content already exists in this project" instead: then look the item up, which can take a moment to
# be visible. Any other error fails.
add_item() {
  local err id attempt
  err=$(mktemp)
  if id=$(gh api graphql -f query='
      mutation($project: ID!, $content: ID!) {
        addProjectV2ItemById(input: { projectId: $project, contentId: $content }) { item { id } }
      }' -f project="$project_id" -f content="$content_id" --jq '.data.addProjectV2ItemById.item.id' 2>"$err"); then
    rm -f "$err"
    echo "$id"
    return 0
  fi
  if ! grep -q 'Content already exists in this project' "$err"; then
    cat "$err" >&2
    rm -f "$err"
    return 1
  fi
  rm -f "$err"
  echo "$content_id was added to the board at the same time by someone else: looking up its item" >&2
  for attempt in 1 2 3 4 5; do
    id=$(find_item) || id=""
    if [ -n "$id" ]; then
      echo "$id"
      return 0
    fi
    sleep "${PROJECT_RETRY_DELAY:-3}"
  done
  echo "$content_id is on the board but its item can't be found" >&2
  return 1
}

item_id=$(add_item)

gh api graphql -f query='
  mutation($project: ID!, $item: ID!, $field: ID!, $option: String!) {
    updateProjectV2ItemFieldValue(input: {
      projectId: $project, itemId: $item, fieldId: $field, value: { singleSelectOptionId: $option }
    }) { projectV2Item { id } }
  }' -f project="$project_id" -f item="$item_id" -f field="$field_id" -f option="$option_id" > /dev/null

echo "$content_id -> $status"
